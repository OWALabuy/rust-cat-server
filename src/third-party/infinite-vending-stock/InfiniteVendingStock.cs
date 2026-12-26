// Upstream: Rustic, Infinite Vending Stock 1.0.3, https://umod.org/plugins/infinite-vending-stock
// License: GPL-3.0-or-later; see ../../licenses/GPL-3.0.txt and NOTICE.md.
// Local 1.0.4: replace self-reload with delayed initialization and bounded stock maintenance.
// Local 1.0.5: externalize config, exclude arbitrage-prone NPC vendors/items (Water Well, Travelling Vendor,
//              teas, weapons, explosives), clamp previously inflated stock on excluded orders, and add vendingstock.audit.
// Local 1.0.6: add ExcludeDeepSea option (exclude all Deep Sea Floating City NPC vending machines) and exclude tactical.gloves.
using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;

namespace Oxide.Plugins
{
    [Info("Infinite Vending Stock", "Rustic", "1.0.6")]
    [Description("Configurable unlimited stock for safe NPC vending machines, excluding rentable shops and arbitrage-prone vendors/items.")]
    public class InfiniteVendingStock : RustPlugin
    {
        private PluginConfig settings;
        private readonly HashSet<NPCVendingMachine> machines = new HashSet<NPCVendingMachine>();
        private Timer maintainTimer;
        private bool stopped;

        private sealed class PluginConfig
        {
            public bool Enabled = true;
            public bool ExcludeDeepSea = true;
            public int StockAmount = 1000000;
            public int ExcludedStockClamp = 10;

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> ExcludedPrefabKeywords = new List<string>
            {
                "waterwell",
                "travellingvendor",
                "rentableshop",
                "weapons",
                "farming",
                "fishexchange"
            };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> ExcludedShopNameKeywords = new List<string>
            {
                "water well",
                "travelling vendor",
                "weapons",
                "black market"
            };

            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> ExcludedItemKeywords = new List<string>
            {
                "tea",
                "rifle.",
                "pistol.",
                "shotgun.",
                "smg.",
                "lmg.",
                "grenade.",
                "ammo.rocket",
                "ammo.grenadelauncher",
                "explosive.",
                "m16a2",
                "hmlmg",
                "minigun",
                "flamethrower",
                "jackhammer",
                "hazmatsuit",
                "jacket.snow",
                "shoes.boots",
                "roadsign.gloves",
                "tactical.gloves",
                "weapon.mod."
            };
        }

        protected override void LoadDefaultConfig()
        {
            settings = new PluginConfig();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<PluginConfig>() ?? new PluginConfig();
            }
            catch (Exception ex)
            {
                PrintError("Failed to read InfiniteVendingStock config; using defaults: " + ex.Message);
                settings = new PluginConfig();
            }

            if (settings.StockAmount < 100) settings.StockAmount = 1000000;
            if (settings.ExcludedStockClamp < 1) settings.ExcludedStockClamp = 1;
            if (settings.ExcludedPrefabKeywords == null) settings.ExcludedPrefabKeywords = new List<string>();
            if (settings.ExcludedShopNameKeywords == null) settings.ExcludedShopNameKeywords = new List<string>();
            if (settings.ExcludedItemKeywords == null) settings.ExcludedItemKeywords = new List<string>();
        }

        private void OnServerInitialized()
        {
            stopped = false;
            int tracked = 0;
            int clamped = 0;
            foreach (var entity in BaseNetworkable.serverEntities)
            {
                if (!(entity is NPCVendingMachine machine) || machine.IsDestroyed || machine is RentableShopVendingMachine)
                    continue;
                if (IsExcludedMachine(machine))
                {
                    if (ClampInflatedStock(machine, clampAll: true)) clamped++;
                    continue;
                }
                if (Track(machine)) tracked++;
            }

            // Rust installs orders asynchronously after ServerInit/PostServerLoad.
            // A bounded registry pass also repairs later order resets and sold-out entries.
            maintainTimer = timer.Every(5f, MaintainStock);
            Puts($"InfiniteVendingStock v1.0.6 ready: enabled={settings.Enabled}, excludeDeepSea={settings.ExcludeDeepSea}, tracked={tracked}, clampedExcluded={clamped}");
        }

        private void OnEntitySpawned(BaseNetworkable entity)
        {
            if (!(entity is NPCVendingMachine machine) || machine.IsDestroyed || machine is RentableShopVendingMachine)
                return;
            if (IsExcludedMachine(machine))
            {
                timer.Once(2f, () =>
                {
                    if (!stopped && machine != null && !machine.IsDestroyed)
                        ClampInflatedStock(machine, clampAll: true);
                });
                return;
            }
            Track(machine);
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (entity is NPCVendingMachine machine) machines.Remove(machine);
        }

        private bool Track(NPCVendingMachine machine)
        {
            if (stopped || machine == null || machine.IsDestroyed || machine is RentableShopVendingMachine)
                return false;
            if (!machines.Add(machine)) return false;
            timer.Once(2f, () => ProcessMachine(machine));
            return true;
        }

        private void MaintainStock()
        {
            if (stopped || !settings.Enabled) return;
            foreach (var machine in new List<NPCVendingMachine>(machines))
            {
                if (machine == null || machine.IsDestroyed || IsExcludedMachine(machine))
                {
                    if (machine != null && !machine.IsDestroyed) ClampInflatedStock(machine, clampAll: true);
                    machines.Remove(machine);
                }
                else
                {
                    ProcessMachine(machine);
                }
            }
        }

        private void OnVendingTransaction(VendingMachine machine)
        {
            var npc = machine as NPCVendingMachine;
            if (npc == null || npc is RentableShopVendingMachine || IsExcludedMachine(npc)) return;
            // Never interfere with native payment or transaction acceptance.
            NextTick(() => ProcessMachine(npc));
        }

        private bool IsDeepSeaMachine(NPCVendingMachine machine)
        {
            if (machine == null) return false;
            var pos = machine.transform.position;
            if (DeepSeaManager.IsInsideDeepSea(pos))
                return true;
            float bound = Math.Max(World.Size * 0.55f, 2200f);
            return Math.Abs(pos.x) > bound || Math.Abs(pos.z) > bound;
        }

        private bool IsExcludedMachine(NPCVendingMachine machine)
        {
            if (machine == null || machine is RentableShopVendingMachine) return true;
            if (settings.ExcludeDeepSea && IsDeepSeaMachine(machine)) return true;
            string prefab = machine.ShortPrefabName ?? machine.PrefabName ?? string.Empty;
            for (int i = 0; i < settings.ExcludedPrefabKeywords.Count; i++)
            {
                string kw = settings.ExcludedPrefabKeywords[i];
                if (!string.IsNullOrEmpty(kw) && prefab.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            string shopName = machine.shopName ?? string.Empty;
            for (int i = 0; i < settings.ExcludedShopNameKeywords.Count; i++)
            {
                string kw = settings.ExcludedShopNameKeywords[i];
                if (!string.IsNullOrEmpty(kw) && shopName.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private bool IsExcludedItem(ItemDefinition def)
        {
            if (def == null || string.IsNullOrEmpty(def.shortname)) return true;
            string sn = def.shortname;
            for (int i = 0; i < settings.ExcludedItemKeywords.Count; i++)
            {
                string kw = settings.ExcludedItemKeywords[i];
                if (!string.IsNullOrEmpty(kw) && sn.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private bool ClampInflatedStock(NPCVendingMachine machine, bool clampAll)
        {
            if (machine == null || machine.IsDestroyed || machine.inventory?.itemList == null) return false;
            bool changed = false;
            int cap = Math.Max(1, settings.ExcludedStockClamp);
            for (int i = 0; i < machine.inventory.itemList.Count; i++)
            {
                Item item = machine.inventory.itemList[i];
                if (item == null || item.amount <= cap) continue;
                if (clampAll || IsExcludedItem(item.info))
                {
                    item.amount = cap;
                    item.MarkDirty();
                    changed = true;
                }
            }
            if (changed)
            {
                machine.RefreshSellOrderStockLevel();
                machine.SendNetworkUpdate();
            }
            return changed;
        }

        private void ProcessMachine(NPCVendingMachine machine)
        {
            if (stopped || !settings.Enabled || machine == null || machine.IsDestroyed
                || IsExcludedMachine(machine) || machine.inventory == null || machine.sellOrders?.sellOrders == null)
                return;

            bool changed = false;
            int cap = Math.Max(1, settings.ExcludedStockClamp);

            // Clamp any excluded items that were previously inflated; restock allowed items.
            foreach (var item in machine.inventory.itemList)
            {
                if (item == null) continue;
                if (IsExcludedItem(item.info))
                {
                    if (item.amount > cap)
                    {
                        item.amount = cap;
                        item.MarkDirty();
                        changed = true;
                    }
                    continue;
                }
                if (item.amount == settings.StockAmount) continue;
                item.amount = settings.StockAmount;
                item.MarkDirty();
                changed = true;
            }

            // Use installed sell orders, not the larger pool of possible vending orders.
            foreach (var order in machine.sellOrders.sellOrders)
            {
                var sellDef = ItemManager.FindItemDefinition(order.itemToSellID);
                if (IsExcludedItem(sellDef)) continue;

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
                    : sellDef;
                if (definition == null) continue;
                var replacement = ItemManager.Create(definition, settings.StockAmount, order.itemToSellIsBP ? 0UL : order.sellSkinId);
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

        [ConsoleCommand("vendingstock.audit")]
        private void CmdAudit(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            var sb = new StringBuilder();
            int idx = 0;
            foreach (var entity in BaseNetworkable.serverEntities)
            {
                if (!(entity is NPCVendingMachine m) || m.IsDestroyed) continue;
                idx++;
                bool exMachine = IsExcludedMachine(m);
                bool deepSea = IsDeepSeaMachine(m);
                sb.AppendLine($"[{idx}] {m.ShortPrefabName} shop='{m.shopName}' deepSea={deepSea} excluded={exMachine} pos=({m.transform.position.x:F0},{m.transform.position.z:F0})");
                if (m.sellOrders?.sellOrders == null) continue;
                foreach (var o in m.sellOrders.sellOrders)
                {
                    var sellDef = ItemManager.FindItemDefinition(o.itemToSellID);
                    var curDef = ItemManager.FindItemDefinition(o.currencyID);
                    string sellSn = sellDef?.shortname ?? o.itemToSellID.ToString();
                    string curSn = curDef?.shortname ?? o.currencyID.ToString();
                    bool exItem = exMachine || IsExcludedItem(sellDef);
                    sb.AppendLine($"    sell={sellSn}{(o.itemToSellIsBP ? "(BP)" : "")}x{o.itemToSellAmount} for={curSn}x{o.currencyAmountPerItem} stock={o.inStock} ex={exItem}");
                }
            }
            arg.ReplyWith(sb.ToString());
        }

        private void Unload()
        {
            stopped = true;
            maintainTimer?.Destroy();
            maintainTimer = null;
            machines.Clear();
        }
    }
}
