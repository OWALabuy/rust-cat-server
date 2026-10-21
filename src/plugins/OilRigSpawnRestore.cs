using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("OilRigSpawnRestore", "OWALabuy", "0.1.1")]
    [Description("Restores saved native oil-rig crate spawn membership without spawning, deleting or refilling crates.")]
    public sealed class OilRigSpawnRestore : RustPlugin
    {
        private const string Native = "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate_oilrig.prefab";
        private const string Offshore = "assets/bundled/prefabs/autospawn/monument/offshore/";
        private const string PatchId = "OWALabuy.OilRigSpawnRestore";
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly FieldInfo EntityField = typeof(SpawnPointInstance).GetField("Entity", Fields);
        private static readonly FieldInfo UserField = typeof(SpawnPointInstance).GetField("parentSpawnPointUser", Fields);
        private static readonly FieldInfo PointField = typeof(SpawnPointInstance).GetField("parentSpawnPoint", Fields);
        private static readonly FieldInfo NotifiedField = typeof(SpawnPointInstance).GetField("notified", Fields);
        private static readonly FieldInfo PointsField = typeof(SpawnGroup).GetField("spawnPoints", Fields);
        private static readonly FieldInfo ActiveField = typeof(BaseSpawnPoint).GetField("spawningActive", Fields);
        private static readonly MethodInfo SetActive = typeof(BaseSpawnPoint).GetMethod("SetSpawningActive", Fields);
        private static readonly FieldInfo MonumentsField = typeof(TerrainPath).GetField("Monuments", Fields);
        private static OilRigSpawnRestore instance;
        private Harmony patches;
        private bool patchReady;
        private int restored, blocked;
        private readonly Dictionary<SpawnGroup, string> warnings = new Dictionary<SpawnGroup, string>();
        private IEnumerable<MonumentInfo> Monuments => TerrainMeta.Path == null ? Enumerable.Empty<MonumentInfo>() :
            MonumentsField?.GetValue(TerrainMeta.Path) as IEnumerable<MonumentInfo> ?? Enumerable.Empty<MonumentInfo>();

        private void Init()
        {
            instance = this;
            try
            {
                if (new[] { EntityField, UserField, PointField, NotifiedField, PointsField, ActiveField, MonumentsField }.Any(f => f == null) || SetActive == null)
                    throw new Exception("Native membership API changed");
                patches = new Harmony(PatchId);
                var spawn = typeof(SpawnGroup).GetMethod("Spawn", Fields, null, new[] { typeof(int) }, null);
                var load = typeof(SaveRestore).GetMethod("Load", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(string), typeof(bool) }, null);
                if (spawn == null || load == null) throw new Exception("Native spawn/load methods unavailable");
                patches.Patch(spawn, prefix: new HarmonyMethod(typeof(SpawnGuard), nameof(SpawnGuard.Prefix)));
                patches.Patch(load, postfix: new HarmonyMethod(typeof(LoadRepair), nameof(LoadRepair.Postfix)));
                patchReady = true;
            }
            catch (Exception e)
            {
                patches?.UnpatchAll(PatchId);
                PrintError("Repair disabled; native APIs must be checked: " + e.Message);
            }
        }
        private static class SpawnGuard
        {
            public static bool Prefix(SpawnGroup __instance) => instance == null || !instance.patchReady || instance.BeforeSpawn(__instance);
        }
        private static class LoadRepair
        {
            // Run before ServerMgr starts spawn ticks and before activity recovery.
            public static void Postfix(bool __result) { if (__result && instance != null && instance.patchReady) instance.Reconcile(); }
        }
        private void OnServerInitialized() { if (patchReady) Reconcile(); }

        // BEGIN MEMBERSHIP REPAIR -- exercised directly by the offline entity harness.
        private static bool Official(MonumentInfo monument) => monument != null &&
            (monument.name == Offshore + "oilrig_1.prefab" || monument.name == Offshore + "oilrig_2.prefab");
        private bool Target(SpawnGroup group) => group != null && group.name == "HackedCrateSpawn" && Official(group.Monument) &&
            Monuments.Contains(group.Monument) && group.transform.IsChildOf(group.Monument.transform);
        private GenericSpawnPoint Point(SpawnGroup group)
        {
            var points = PointsField.GetValue(group) as BaseSpawnPoint[];
            if (group.maxPopulation != 1 || group.prefabs == null || group.prefabs.Count != 1 ||
                group.prefabs[0]?.prefab?.resourcePath != Native || points == null || points.Length != 1 ||
                !(points[0] is GenericSpawnPoint) || !points[0].transform.IsChildOf(group.transform))
                throw new Exception("Unsupported native group geometry/capacity/prefab; no guesses");
            return (GenericSpawnPoint)points[0];
        }
        private static bool Near(HackableLockedCrate crate, BaseSpawnPoint point)
        {
            var delta = crate.transform.position - point.transform.position;
            // Official current rigs: settled rigidbody drift stays within the spawn room.
            return delta.x * delta.x + delta.z * delta.z <= 9f && Math.Abs(delta.y) <= 1.25f;
        }
        private static bool Complete(SpawnPointInstance link, HackableLockedCrate crate, SpawnGroup group, BaseSpawnPoint point) =>
            link != null && ReferenceEquals(EntityField.GetValue(link), crate) && ReferenceEquals(UserField.GetValue(link), group) &&
            ReferenceEquals(PointField.GetValue(link), point) && (bool)NotifiedField.GetValue(link) &&
            link.blockSpawnHandlerRespawns && group.SpawnInstances.Count(x => ReferenceEquals(x, link)) == 1;
        private readonly HashSet<HackableLockedCrate> nativeCrates = new HashSet<HackableLockedCrate>();
        private bool cratesIndexed;
        private void RebuildCrateIndex()
        {
            nativeCrates.Clear();
            foreach (var crate in BaseNetworkable.serverEntities.OfType<HackableLockedCrate>())
                if (crate != null && !crate.IsDestroyed && crate.PrefabName == Native) nativeCrates.Add(crate);
            cratesIndexed = true;
        }
        private void OnEntitySpawned(HackableLockedCrate crate)
        { if (crate != null && crate.PrefabName == Native) nativeCrates.Add(crate); }
        private void OnEntityKill(HackableLockedCrate crate)
        { if (!ReferenceEquals(crate, null)) nativeCrates.Remove(crate); }
        private HackableLockedCrate[] Candidates(BaseSpawnPoint point)
        {
            if (!cratesIndexed) RebuildCrateIndex();
            nativeCrates.RemoveWhere(crate => crate == null || crate.IsDestroyed);
            return nativeCrates.Where(crate => crate.PrefabName == Native && Near(crate, point)).ToArray();
        }
        private bool Repair(SpawnGroup group)
        {
            var point = Point(group);
            var candidates = Candidates(point);
            if (candidates.Length > 1) throw new Exception("Multiple existing native crates; retain contents and resolve conflict explicitly");
            if (candidates.Length == 0)
            {
                if (group.currentPopulation != 0) throw new Exception("Tracked crate outside supported spawn room or stale native membership");
                return true; // Preserve ordinary spawning when the native crate is absent.
            }
            var crate = candidates[0];
            var existing = crate.GetComponent<SpawnPointInstance>();
            if (Complete(existing, crate, group, point)) return true;
            if (existing != null || group.currentPopulation != 0 || crate.OwnerID != 0 || !crate.enableSaving || crate.transform.parent != null)
                throw new Exception("Partial/foreign membership or non-native ownership; no changes");

            var wasActive = (bool)ActiveField.GetValue(point);
            var link = crate.gameObject.AddComponent<SpawnPointInstance>();
            try
            {
                EntityField.SetValue(link, crate);
                UserField.SetValue(link, group);
                PointField.SetValue(link, point);
                link.blockSpawnHandlerRespawns = true;
                group.ObjectSpawned(link);
                // Do not call Notify(): GenericSpawnPoint.ObjectSpawned replays Unity spawn
                // events/effects. Restore only registration and availability, not gameplay.
                SetActive.Invoke(point, new object[] { false });
                NotifiedField.SetValue(link, true); // Native OnDestroy/Retire now deregisters normally.
                if (!Complete(link, crate, group, point) || (bool)ActiveField.GetValue(point))
                    throw new Exception("Membership verification failed");
            }
            catch
            {
                NotifiedField.SetValue(link, false);
                try { if (group.SpawnInstances.Contains(link)) group.ObjectRetired(link); }
                finally
                {
                    try { SetActive.Invoke(point, new object[] { wasActive }); }
                    finally { UnityEngine.Object.DestroyImmediate(link); }
                }
                throw;
            }
            restored++;
            Puts("Restored native crate membership at " + group.Monument.name + "; existing loot/hack state retained.");
            return true;
        }
        private bool BeforeSpawn(SpawnGroup group)
        {
            if (!Target(group)) return true;
            if (Rust.Application.isLoadingSave) return false; // Never refill during partial save loading.
            try { var result = Repair(group); warnings.Remove(group); return result; }
            catch (Exception e)
            {
                blocked++;
                if (!warnings.TryGetValue(group, out var previous) || previous != e.Message)
                { warnings[group] = e.Message; PrintWarning(group.Monument.name + ": native refill blocked: " + e.Message); }
                return false;
            }
        }
        // END MEMBERSHIP REPAIR

        private void Reconcile()
        {
            RebuildCrateIndex(); // Startup/load or explicit administrator reconciliation only.
            foreach (var group in Monuments.Where(Official).SelectMany(m => m.GetComponentsInChildren<SpawnGroup>(true)).Where(Target).ToArray())
                BeforeSpawn(group); // Reconciliation never invokes Spawn, Clear, loot or hack APIs.
        }
        [ConsoleCommand("oilrigspawn.reconcile")]
        private void ReconcileCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null) return;
            if (!patchReady) { arg.ReplyWith("Repair disabled; check native API compatibility."); return; }
            Reconcile();
            Status(arg);
        }
        [ConsoleCommand("oilrigspawn.status")]
        private void Status(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null) return;
            var sites = Monuments.Where(Official).SelectMany(m => m.GetComponentsInChildren<SpawnGroup>(true)).Where(Target).Select(g =>
            {
                try
                {
                    var point = Point(g); var crates = Candidates(point);
                    return new { Monument = g.Monument.name, Population = g.currentPopulation, Crates = crates.Length,
                        Linked = crates.Count(c => Complete(c.GetComponent<SpawnPointInstance>(), c, g, point)),
                        Problem = warnings.TryGetValue(g, out var message) ? message : null };
                }
                catch (Exception e) { return new { Monument = g.Monument.name, Population = g.currentPopulation, Crates = -1, Linked = 0, Problem = e.Message }; }
            }).ToArray();
            arg.ReplyWith(Newtonsoft.Json.JsonConvert.SerializeObject(new { patchReady, restored, blocked, sites }));
        }
        private void Unload()
        {
            patchReady = false; nativeCrates.Clear(); cratesIndexed = false;
            patches?.UnpatchAll(PatchId);
            if (ReferenceEquals(instance, this)) instance = null;
            // Restored native components remain: destroying them would retire live crates.
        }
    }
}
