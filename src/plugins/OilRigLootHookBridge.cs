using System;
using System.Linq;
using System.Reflection;
using Oxide.Core.Plugins;
namespace Oxide.Plugins
{
    [Info("OilRigLootHookBridge", "OWALabuy", "0.1.0")]
    [Description("Temporary correct loot-hook forwarding for OilRigWaves 0.2.1; remove after deploying the permanent fix.")]
    public sealed class OilRigLootHookBridge : RustPlugin
    {
        [PluginReference] private Plugin OilRigWaves;
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        // No permission overrides, item creation, reward application or manual phase writes.
        private void Forward(BasePlayer player, BaseEntity entity)
        {
            if (player == null || entity == null || OilRigWaves == null || !OilRigWaves.IsLoaded || OilRigWaves.Version.ToString() != "0.2.1") return;
            try
            {
                var start = OilRigWaves.GetType().GetMethod("StartActualLoot", Fields, null, new[] { typeof(BasePlayer), typeof(BaseEntity) }, null);
                if (start == null) throw new Exception("Original guarded loot transition unavailable");
                start.Invoke(OilRigWaves, new object[] { player, entity });
            }
            catch (Exception e) { PrintError("Loot forwarding failed: " + e.GetBaseException().Message); }
        }
        private void OnLootEntity(BasePlayer player, BaseEntity entity) => NextTick(() => Forward(player, entity));
        private object CanMoveItem(Item item, PlayerInventory inventory, ItemContainerId target, int slot, int amount, ItemMoveModifier modifiers)
        {
            Forward(inventory?.GetBaseEntity() as BasePlayer, item?.parent?.entityOwner);
            return null;
        }
        private object CanAcceptItem(ItemContainer destination, Item item, int targetPos, BasePlayer player)
        {
            Forward(destination?.playerOwner, item?.parent?.entityOwner);
            return null;
        }
        [ConsoleCommand("oilrigloot.inspect")]
        private void Inspect(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null || OilRigWaves == null) return;
            var type = OilRigWaves.GetType();
            var claim = type.GetMethod("Claim", Fields);
            var lootRule = type.GetMethod("LootRule", Fields);
            var memberIn = type.GetMethod("MemberIn", Fields);
            var rows = BasePlayer.activePlayerList.Where(p => p.inventory?.loot?.entitySource != null).Select(p => {
                var loot = p.inventory.loot; var entity = loot.entitySource;
                var run = claim.Invoke(OilRigWaves, new object[] { entity });
                var storage = entity as StorageContainer;
                return new { Owned = run != null, Prefab = entity.PrefabName,
                    AuthorizedInZone = run != null && (bool)memberIn.Invoke(OilRigWaves, new object[] {run, p}),
                    LootAllowed = lootRule.Invoke(OilRigWaves, new object[] {p,entity}) == null,
                    Attached = storage?.inventory != null && loot.containers.Contains(storage.inventory),
                    Lootable = storage is HackableLockedCrate crate ? crate.isLootable : (bool?)null,
                    Items = storage?.inventory?.itemList.Count };
            }).ToArray();
            arg.ReplyWith(Newtonsoft.Json.JsonConvert.SerializeObject(rows));
        }
        private void OnServerInitialized()
        {
            // Players may already have an authorized crate UI open when the bridge loads.
            NextTick(() => {
                foreach (var player in BasePlayer.activePlayerList.ToArray())
                    Forward(player, player.inventory?.loot?.entitySource);
            });
        }
    }
}
