// Upstream: Rustic, Infinite Vending Stock 1.0.3, https://umod.org/plugins/infinite-vending-stock
// License: GPL-3.0-or-later; see ../../licenses/GPL-3.0.txt and NOTICE.md.
// Local 1.0.4: replace self-reload with delayed initialization and bounded stock maintenance.
using System.Collections.Generic;

namespace Oxide.Plugins
{
    [Info("Infinite Vending Stock", "Rustic", "1.0.4")]
    [Description("Unlimited stock for NPC vending machines, excluding rentable shops")]
    public class InfiniteVendingStock : CovalencePlugin
    {
        private const int StockAmount = 1000000;
        private readonly HashSet<NPCVendingMachine> machines = new HashSet<NPCVendingMachine>();
        private bool stopped;

        private void OnServerInitialized()
        {
            foreach (var entity in BaseNetworkable.serverEntities)
                Track(entity as NPCVendingMachine);

            // Rust installs orders asynchronously after ServerInit/PostServerLoad.
            // A bounded registry pass also repairs later order resets and sold-out entries.
            timer.Every(5f, MaintainStock);
        }

        private void OnEntitySpawned(BaseNetworkable entity) => Track(entity as NPCVendingMachine);

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (entity is NPCVendingMachine machine) machines.Remove(machine);
        }

        private void Track(NPCVendingMachine machine)
        {
            if (stopped || machine == null || machine.IsDestroyed || machine is RentableShopVendingMachine)
                return;
            if (!machines.Add(machine)) return;
            timer.Once(2f, () => RestockItems(machine));
        }

        private void MaintainStock()
        {
            if (stopped) return;
            foreach (var machine in new List<NPCVendingMachine>(machines))
            {
                if (machine == null || machine.IsDestroyed)
                    machines.Remove(machine);
                else
                    RestockItems(machine);
            }
        }

        private void OnVendingTransaction(VendingMachine machine)
        {
            var npc = machine as NPCVendingMachine;
            if (npc == null || npc is RentableShopVendingMachine) return;
            // Never interfere with native payment or transaction acceptance.
            NextTick(() => RestockItems(npc));
        }

        private void RestockItems(NPCVendingMachine machine)
        {
            if (stopped || machine == null || machine.IsDestroyed || machine is RentableShopVendingMachine ||
                machine.inventory == null || machine.sellOrders?.sellOrders == null)
                return;

            bool changed = false;
            foreach (var item in machine.inventory.itemList)
            {
                if (item.amount == StockAmount) continue;
                item.amount = StockAmount;
                item.MarkDirty();
                changed = true;
            }

            // Use installed sell orders, not the larger pool of possible vending orders.
            foreach (var order in machine.sellOrders.sellOrders)
            {
                bool found = false;
                foreach (var item in machine.inventory.itemList)
                {
                    bool matches = order.itemToSellIsBP
                        ? item.info.shortname == "blueprintbase" && item.blueprintTarget == order.itemToSellID
                        : item.info.itemid == order.itemToSellID && (order.sellSkinId == 0 || item.skin == order.sellSkinId);
                    if (matches) { found = true; break; }
                }
                if (found || order.itemToSellAmount <= 0) continue;
                var definition = order.itemToSellIsBP
                    ? ItemManager.FindItemDefinition("blueprintbase")
                    : ItemManager.FindItemDefinition(order.itemToSellID);
                if (definition == null) continue;
                var replacement = ItemManager.Create(definition, StockAmount, order.itemToSellIsBP ? 0UL : order.sellSkinId);
                if (replacement == null) continue;
                if (order.itemToSellIsBP) replacement.blueprintTarget = order.itemToSellID;
                if (!replacement.MoveToContainer(machine.inventory))
                {
                    replacement.Remove();
                    continue;
                }
                changed = true;
            }
            if (!changed) return;
            machine.RefreshSellOrderStockLevel();
            machine.SendNetworkUpdate();
        }

        private void Unload()
        {
            stopped = true;
            machines.Clear();
        }
    }
}
