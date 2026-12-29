using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Oxide.Plugins
{
    [Info("Main Inventory Sort", "OWALabuy", "0.2.0")]
    [Description("Sorts only the player's main inventory without moving or merging items.")]
    public class MainInventorySort : RustPlugin
    {
        private const string DefaultPermission = "maininventorysort.use";
        private const string DefaultChatCommand = "sortinv";

        private PluginConfig settings;

        private sealed class PluginConfig
        {
            public bool Enabled = true;
            public string ChatCommand = DefaultChatCommand;
            public string PermissionName = DefaultPermission;

            [JsonExtensionData]
            public Dictionary<string, JToken> Extra;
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
                PrintWarning("Invalid MainInventorySort config; using defaults: " + ex.Message);
                settings = new PluginConfig();
            }

            if (settings.Extra != null)
            {
                if (settings.Extra.TryGetValue("Chat command", out JToken cmdTok) && cmdTok.Type == JTokenType.String)
                {
                    settings.ChatCommand = (string)cmdTok;
                }
                if (settings.Extra.TryGetValue("Permission", out JToken permTok) && permTok.Type == JTokenType.String)
                {
                    settings.PermissionName = (string)permTok;
                }
                settings.Extra = null;
            }

            if (string.IsNullOrWhiteSpace(settings.ChatCommand))
                settings.ChatCommand = DefaultChatCommand;
            else
                settings.ChatCommand = settings.ChatCommand.Trim();

            if (string.IsNullOrWhiteSpace(settings.PermissionName))
                settings.PermissionName = DefaultPermission;
            else
                settings.PermissionName = settings.PermissionName.Trim();
        }

        protected override void SaveConfig()
        {
            Config.WriteObject(settings, true);
        }

        private void Init()
        {
            permission.RegisterPermission(settings.PermissionName, this);
            cmd.AddChatCommand(settings.ChatCommand, this, nameof(SortInventory));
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

        private void SortInventory(BasePlayer player, string command, string[] args)
        {
            if (settings == null || !settings.Enabled)
                return;

            if (player == null || !player.IsConnected || player.IsDead() || player.IsWounded() || player.IsSleeping())
                return;

            if (!permission.UserHasPermission(player.UserIDString, settings.PermissionName))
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
