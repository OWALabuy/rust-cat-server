using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Oxide.Core;
using UnityEngine;
namespace Oxide.Plugins
{
    [Info("OilRigDiagnostics", "OWALabuy", "0.1.0")]
    [Description("Read-only server oil-rig diagnostics and bounded native-crate birth evidence; never changes entities.")]
    public class OilRigDiagnostics : RustPlugin
    {
        private const string Native = "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate_oilrig.prefab";
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly List<object> births = new List<object>();
        private static object V(object o, string n) => o?.GetType().GetField(n, Fields)?.GetValue(o);
        private static object P(Vector3 p) => new { X=p.x,Y=p.y,Z=p.z };
        private void Init()
        {
            var file="OilRigDiagnostics/births-"+SaveRestore.WipeId;
            if (!Interface.Oxide.DataFileSystem.ExistsDatafile(file)) return;
            try { births.AddRange(Interface.Oxide.DataFileSystem.ReadObject<List<object>>(file).Take(128)); }
            catch (Exception e) { PrintWarning("Existing birth journal unreadable; capture disabled: "+e.Message); captureEnabled=false; }
        }
        private bool captureEnabled=true;
        private void OnEntitySpawned(BaseNetworkable entity)
        {
            var crate = entity as HackableLockedCrate;
            if (!captureEnabled || crate == null || crate.PrefabName != Native || births.Count >= 128) return;
            births.Add(new {Utc=DateTime.UtcNow,Map=SaveRestore.WipeId,Id=crate.net?.ID.Value,Position=P(crate.transform.position),
                LoadingSave=Rust.Application.isLoadingSave,Stack=new System.Diagnostics.StackTrace(false).ToString()});
            // Write on the next frame to avoid file I/O inside the original Spawn call.
            NextTick(() => {
                try { Interface.Oxide.DataFileSystem.WriteObject("OilRigDiagnostics/births-"+SaveRestore.WipeId,births); }
                catch(Exception e) {captureEnabled=false;PrintError("Birth journal write failed: "+e.Message);}
            });
        }
        [ConsoleCommand("oilrig.diagnostics")]
        private void Inspect(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null) return;
            try
            {
                var monuments = ((IEnumerable<MonumentInfo>)V(TerrainMeta.Path,"Monuments")).Where(m=>m.name.Contains("oilrig")).ToArray();
                var crates=BaseNetworkable.serverEntities.OfType<HackableLockedCrate>().Where(c=>!c.IsDestroyed).ToArray();
                var world = World.Serialization;
                bool loaded = false;
                if (world == null) {world=new WorldSerialization();world.Load(System.IO.Path.Combine(World.MapFolderName,World.MapFileName));loaded=true;}
                var mapRows = world.world?.prefabs?.Where(p=>p.id==StringPool.Get(Native)).Select(p=>new {p.category,p.id,Position=new {X=p.position.x,Y=p.position.y,Z=p.position.z}}).ToArray();
                var rows=monuments.Select(m=>new {
                    Monument=m.name,Origin=P(m.transform.position),
                    SceneCrates=m.GetComponentsInChildren<SceneToPrefabSpawner>(true).SelectMany(sp=>sp.EntitiesToSpawn.Where(e=>e.PrefabName==Native).Select(e=>new {Spawner=sp.name,Local=P(m.transform.InverseTransformPoint(sp.transform.TransformPoint(e.Position))),World=P(sp.transform.TransformPoint(e.Position))})).ToArray(),
                    Groups=m.GetComponentsInChildren<SpawnGroup>(true).Where(g=>g.name=="HackedCrateSpawn").Select(g=>new {g.name,g.shouldBlockSpawnedEntitySaving,g.preventDuplicates,g.forceInitialSpawn,g.wantsInitialSpawn,Points=(V(g,"spawnPoints") as BaseSpawnPoint[])?.Select(p=>new {Type=p.GetType().Name,Local=P(m.transform.InverseTransformPoint(p.transform.position))}).ToArray()}).ToArray(),
                    Crates=crates.Where(c=>Vector3.Distance(c.transform.position,m.transform.position)<160f).Select(c=>new {
                        Id=c.net.ID.Value,Prefab=c.PrefabName,Local=P(m.transform.InverseTransformPoint(c.transform.position)),World=P(c.transform.position),
                        c.enableSaving,Owner=c.OwnerID,Parent=c.transform.parent?.name,SpawnLinked=c.GetComponent<SpawnPointInstance>()!=null,
                        SpawnGroup=(V(c.GetComponent<SpawnPointInstance>(),"parentSpawnPointUser") as SpawnGroup)?.name,
                        c.isLootable,Hacking=c.IsBeingHacked(),Hacked=c.IsFullyHacked(),Looted=c.HasBeenLooted(),Items=c.inventory?.itemList.Count,
                        InventoryOwner=c.inventory?.entityOwner?.PrefabName
                    }).ToArray()
                }).ToArray();
                var file="OilRigDiagnostics/inspection-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff");
                Interface.Oxide.DataFileSystem.WriteObject(file,new {Utc=DateTime.UtcNow,Map=SaveRestore.WipeId,MapCrates=mapRows,Sites=rows});
                arg.ReplyWith(Newtonsoft.Json.JsonConvert.SerializeObject(new {File=file,MapCrates=mapRows,Sites=rows}));
                if(loaded)world.Clear();
            }
            catch(Exception e){arg.ReplyWith("Read-only diagnostics stopped: "+e.Message);}
        }
    }
}
