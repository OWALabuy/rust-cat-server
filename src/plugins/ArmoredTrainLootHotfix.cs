using System;
using System.Reflection;
using HarmonyLib;
using Oxide.Core.Plugins;

namespace Oxide.Plugins
{
    [Info("ArmoredTrainLootHotfix", "Rust PVE", "0.1.0")]
    [Description("Live compatibility bridge for ArmoredTrainEvent 0.2.9 player inventory ownership.")]
    public class ArmoredTrainLootHotfix : RustPlugin
    {
        [PluginReference] private Plugin ArmoredTrainEvent;
        private const string PatchId = "rustpve.armoredtrain.playerinventory.hotfix";
        private Harmony harmony;
        private void OnServerInitialized() => Apply();
        private void OnPluginLoaded(Plugin plugin) { if (plugin.Name == "ArmoredTrainEvent") { ArmoredTrainEvent = plugin; Apply(); } }
        private void OnPluginUnloaded(Plugin plugin) { if (plugin.Name == "ArmoredTrainEvent") Remove(); }
        private void Unload() => Remove();
        private void Remove() { harmony?.UnpatchAll(PatchId); harmony = null; }
        private void Apply()
        {
            Remove();
            if (ArmoredTrainEvent == null || ArmoredTrainEvent.Version.ToString() != "0.2.9") return;
            var method = AccessTools.Method(ArmoredTrainEvent.GetType(), "Source", new[] { typeof(BaseEntity) });
            if (method == null || !method.ReturnType.IsClass) { PrintError("Unexpected Source signature; not patched."); return; }
            harmony = new Harmony(PatchId);
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(ArmoredTrainLootHotfix), nameof(SourcePrefix)));
            Puts("Patched player inventory ownership in place; no event entities or inventories changed.");
        }
        // Skipping the original leaves its reference return value null. NPC ownership is unchanged.
        private static bool SourcePrefix(BaseEntity __0) => !(__0 is BasePlayer player && !player.IsNpc);
        [ConsoleCommand("armoredtrain.loothotfix")]
        private void Status(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            var method = ArmoredTrainEvent == null ? null : AccessTools.Method(ArmoredTrainEvent.GetType(), "Source", new[] { typeof(BaseEntity) });
            bool active = method != null && Harmony.GetPatchInfo(method)?.Owners.Contains(PatchId) == true;
            int players = 0, blocked = 0;
            foreach (var player in BasePlayer.activePlayerList)
            {
                if (player.IsNpc || player.GetParentEntity() == null) continue;
                players++;
                if (ArmoredTrainEvent?.Call("Source", player) != null) blocked++;
            }
            arg.ReplyWith("Active=" + active + " parentedPlayers=" + players + " misclassifiedPlayers=" + blocked);
        }
    }
}
