// Upstream: Rustic, Infinite Vending Stock 1.0.3, https://umod.org/plugins/infinite-vending-stock
// License: GPL-3.0-or-later; see ../../licenses/GPL-3.0.txt and NOTICE.md.
// Modified 2026-10-01: removed initialization self-reload command only.
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Core.Libraries.Covalence;
using Oxide.Game.Rust.Cui;
using UnityEngine;
using static NPCVendingMachine;

namespace Oxide.Plugins
{
    [Info("Infinite Vending Stock", "Rustic", "1.0.3")]
    [Description("A very simple plugin unblocking buy amount limit and giving unlimited stock to all NPC Vending Machines")]

    public class InfiniteVendingStock : CovalencePlugin
    {

        private void OnServerInitialized()
        {
            
            foreach (var entity in BaseNetworkable.serverEntities)
            {
                if(entity is NPCVendingMachine vendingMachine)
                    RestockItems(vendingMachine);
            }
        }

        private void OnVendingTransaction(NPCVendingMachine vendingMachine)
        {
            NextTick(() =>
            {
                if (vendingMachine != null && !vendingMachine.IsDestroyed)
                {
                    RestockItems(vendingMachine);
                }
            });
        }

        private void RestockItems(NPCVendingMachine vendingMachine)
        {
            if(vendingMachine is RentableShopVendingMachine) return;
            
            foreach (var item in vendingMachine.inventory.itemList)
            {
                if (item.amount != 1000000)
                {
                    item.amount = 1000000;
                    item.MarkDirty();
                }
            }
        }

    }
}