using System;
using System.Collections.Generic;
using Oxide.Core.Libraries.Covalence;

namespace Oxide.Plugins
{
    [Info("Main Inventory Sort", "OWALabuy", "0.1.0")]
    [Description("Sorts only the player's main inventory without moving or merging items.")]
    public class MainInventorySort : RustPlugin
    {
        private const string UsePermission = "maininventorysort.use";

        private void Init()
        {
            permission.RegisterPermission(UsePermission, this);
        }

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Done"] = "Main inventory sorted.",
                ["NoPermission"] = "You don't have permission to sort your inventory.",
                ["Unavailable"] = "Your main inventory is unavailable."
            }, this, "en");
            var zh = new Dictionary<string, string>
            {
                ["Done"] = "主背包已理顺。",
                ["NoPermission"] = "你没有整理背包的权限。",
                ["Unavailable"] = "主背包暂不可用。"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");
            var ru = new Dictionary<string, string>
            {
                ["Done"] = "Основной инвентарь отсортирован.",
                ["NoPermission"] = "У вас нет прав на сортировку инвентаря.",
                ["Unavailable"] = "Основной инвентарь временно недоступен."
            };
            lang.RegisterMessages(ru, this, "ru");
        }

        [ChatCommand("sortinv")]
        private void SortInventory(BasePlayer player, string command, string[] args)
        {
            if (player == null || !player.IsConnected || player.IsDead())
                return;

            if (!permission.UserHasPermission(player.UserIDString, UsePermission))
            {
                Reply(player, "NoPermission");
                return;
            }

            var main = player.inventory?.containerMain;
            if (main == null)
            {
                Reply(player, "Unavailable");
                return;
            }

            // Keep every Item instance, amount, skin, condition and provenance intact.
            // Only the slots in the player's own main inventory are changed.
            var sorted = new List<Item>(main.itemList);
            sorted.Sort((a, b) =>
            {
                var category = a.info.category.CompareTo(b.info.category);
                if (category != 0) return category;
                var name = string.Compare(a.info.shortname, b.info.shortname, StringComparison.Ordinal);
                if (name != 0) return name;
                var quantity = b.amount.CompareTo(a.amount);
                return quantity != 0 ? quantity : a.position.CompareTo(b.position);
            });

            for (var slot = 0; slot < sorted.Count; slot++)
            {
                if (sorted[slot].position == slot) continue;
                sorted[slot].position = slot;
                sorted[slot].MarkDirty();
            }
            main.MarkDirty();
        }

        private void Reply(BasePlayer player, string key)
        {
            string code = lang.GetLanguage(player.UserIDString) ?? "en";
            SendReply(player, lang.GetMessageByLanguage(key, this,
                code.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : code));
        }
    }
}
