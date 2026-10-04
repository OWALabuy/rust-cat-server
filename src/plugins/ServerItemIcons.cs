using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using HarmonyLib;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;

namespace Oxide.Plugins
{
    [Info("ServerItemIcons", "OWALabuy", "0.1.0")]
    [Description("Local artwork for explicitly registered custom items; reuses ImageLibrary and changes only icon CRCs.")]
    public class ServerItemIcons : RustPlugin
    {
        [PluginReference] private Plugin ImageLibrary;
        private const string PatchId = "owalabuy.serveritemicons";
        private static ServerItemIcons instance;
        private Harmony harmony;
        private Settings settings;
        private bool initialized, stopped, importing;
        private int generation;
        private Dictionary<string, Dictionary<ulong, uint>> icons = new Dictionary<string, Dictionary<ulong, uint>>(StringComparer.Ordinal);

        private sealed class Binding
        {
            public string Shortname;
            public ulong Skin;
            public string Icon;
            public string Label;
        }
        private sealed class Settings { public List<Binding> Bindings = new List<Binding>(); }

        protected override void LoadDefaultConfig()
        {
            // Installation uses the reviewed template; an unconfigured plugin owns no items.
            Config.WriteObject(new Settings(), true);
        }
        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                var candidate = Config.ReadObject<Settings>();
                if (candidate?.Bindings == null || candidate.Bindings.Count > 256) throw new InvalidOperationException("Invalid bindings list");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var row in candidate.Bindings)
                {
                    if (row == null || string.IsNullOrEmpty(row.Shortname) || row.Skin == 0 ||
                        string.IsNullOrEmpty(row.Icon) || !Regex.IsMatch(row.Icon, "^[a-zA-Z0-9_.-]+$") ||
                        !seen.Add(row.Shortname + "/" + row.Skin.ToString(CultureInfo.InvariantCulture)))
                        throw new InvalidOperationException("Invalid or duplicate item binding");
                    // ZaoPills already owns its own artwork; never compete for those identities.
                    if (row.Icon.StartsWith("zao.", StringComparison.Ordinal) || row.Skin >= 9100000000000000001UL)
                        throw new InvalidOperationException("ZaoPills identities are managed by ZaoPills");
                }
                settings = candidate;
            }
            catch (Exception error) { settings = null; PrintError("Icon configuration rejected: " + error.Message); }
        }

        private void Init() { instance = this; }
        private void OnServerInitialized()
        {
            if (settings == null) return;
            try
            {
                foreach (var row in settings.Bindings)
                    if (ItemManager.FindItemDefinition(row.Shortname) == null) throw new InvalidOperationException("Unknown item shortname: " + row.Shortname);
                harmony = new Harmony(PatchId);
                // Keep the native CanStack result and all other plugins' stack rules.
                // Updating both visual CRCs first prevents an old/new image mismatch alone blocking a stack.
                harmony.Patch(AccessTools.Method(typeof(Item), "CanStack", new[] { typeof(Item) }),
                    prefix: new HarmonyMethod(typeof(ServerItemIcons), nameof(BeforeCanStack)));
                initialized = true;
                ImportIcons();
            }
            catch (Exception error) { harmony?.UnpatchAll(PatchId); initialized = false; PrintError("Icon initialization failed: " + error.Message); }
        }
        private void OnPluginLoaded(Plugin plugin)
        {
            if (plugin?.Name == "ImageLibrary" && initialized) NextTick(ImportIcons);
        }
        private void OnPluginUnloaded(Plugin plugin)
        {
            if (plugin?.Name != "ImageLibrary") return;
            generation++;
            importing = false;
            // Existing CRCs remain in FileStorage. Keep images already applied to items.
        }
        private void Unload()
        {
            stopped = true; initialized = false; generation++;
            harmony?.UnpatchAll(PatchId);
            if (instance == this) instance = null;
        }

        private static uint BigEndian(byte[] data, int offset) => (uint)data[offset] << 24 | (uint)data[offset + 1] << 16 | (uint)data[offset + 2] << 8 | data[offset + 3];
        private static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }
        private static void ValidatePng(byte[] bytes)
        {
            byte[] signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
            if (bytes == null || bytes.Length < 33 || bytes.Length > 2 * 1024 * 1024 || !signature.SequenceEqual(bytes.Take(8)) ||
                BigEndian(bytes, 8) != 13 || bytes[12] != 73 || bytes[13] != 72 || bytes[14] != 68 || bytes[15] != 82)
                throw new InvalidOperationException("Invalid PNG header/size");
            uint width = BigEndian(bytes, 16), height = BigEndian(bytes, 20);
            if (width == 0 || height == 0 || width > 512 || height > 512 || bytes[24] != 8 || bytes[25] != 6)
                throw new InvalidOperationException("Expected 8-bit RGBA PNG no larger than 512x512");
        }
        private void ImportIcons()
        {
            if (stopped || !initialized || settings == null || importing) return;
            if (ImageLibrary == null || !ImageLibrary.IsLoaded) { PrintWarning("ImageLibrary unavailable; existing item icons retained."); return; }
            if (settings.Bindings.Count == 0) { Puts("No custom item bindings configured."); return; }
            try
            {
                var payload = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var row in settings.Bindings)
                {
                    if (aliases.ContainsKey(row.Icon)) continue;
                    byte[] bytes = File.ReadAllBytes(Path.Combine(Interface.Oxide.DataDirectory, Name, "icons", row.Icon + ".png"));
                    ValidatePng(bytes);
                    string alias = "serveritemicons." + row.Icon + "." + Hash(bytes);
                    payload.Add(alias, bytes); aliases.Add(row.Icon, alias);
                }
                int token = ++generation; importing = true;
                ImageLibrary.Call("ImportImageData", Name, payload, 0UL, false, new Action(() =>
                {
                    if (stopped || token != generation || ImageLibrary == null || !ImageLibrary.IsLoaded) return;
                    try
                    {
                        var loaded = new Dictionary<string, Dictionary<ulong, uint>>(StringComparer.Ordinal);
                        foreach (var row in settings.Bindings)
                        {
                            string alias = aliases[row.Icon]; uint crc;
                            if (!ImageLibrary.Call<bool>("HasImage", alias, 0UL) ||
                                !uint.TryParse(ImageLibrary.Call<string>("GetImage", alias, 0UL, false), out crc) || crc == 0)
                                throw new InvalidOperationException("ImageLibrary did not import " + row.Icon);
                            Dictionary<ulong, uint> skins;
                            if (!loaded.TryGetValue(row.Shortname, out skins)) loaded.Add(row.Shortname, skins = new Dictionary<ulong, uint>());
                            skins.Add(row.Skin, crc);
                        }
                        icons = loaded;
                        int changed = RefreshKnownItems();
                        Puts("Imported " + settings.Bindings.Count + " icons; refreshed " + changed + " existing item stacks. No items granted or moved.");
                    }
                    catch (Exception error) { PrintError("Image registration failed; previous icons retained: " + error.Message); }
                    finally { importing = false; }
                }));
                timer.Once(60f, () => { if (!stopped && generation == token && importing) { generation++; importing = false; PrintWarning("ImageLibrary import timed out; previous icons retained. Retry servericons.reload when ready."); } });
            }
            catch (Exception error) { importing = false; PrintError("Icon import rejected; previous icons retained: " + error.Message); }
        }

        private uint Lookup(string shortname, ulong skin)
        {
            Dictionary<ulong, uint> skins; uint crc;
            return shortname != null && skin != 0 && icons.TryGetValue(shortname, out skins) && skins.TryGetValue(skin, out crc) ? crc : 0;
        }
        private bool ApplyIcon(Item item)
        {
            if (!initialized || item?.info == null) return false;
            uint crc = Lookup(item.info.shortname, item.skin);
            if (crc == 0 || item.iconImageId == crc) return false;
            item.iconImageId = crc;
            item.MarkDirty();
            return true;
        }
        private string GetIcon(string shortname, ulong skin)
        {
            uint crc = Lookup(shortname, skin);
            return crc == 0 ? null : crc.ToString(CultureInfo.InvariantCulture);
        }
        private static void BeforeCanStack(Item __instance, Item item)
        {
            instance?.ApplyIcon(__instance);
            instance?.ApplyIcon(item);
        }
        private void OnItemAddedToContainer(ItemContainer container, Item item) { RefreshItem(item); }
        private void OnItemStacked(Item target, Item source, ItemContainer container, int amount) { ApplyIcon(target); }
        private void OnItemCreated(Item item) { ApplyIcon(item); }
        private void OnPlayerConnected(BasePlayer player) { NextTick(() => { if (!stopped) RefreshPlayer(player); }); }
        private void OnLootEntity(BasePlayer player, BaseEntity entity)
        {
            var storage = entity as StorageContainer;
            if (storage != null) RefreshContainer(storage.inventory);
            var corpse = entity as LootableCorpse;
            if (corpse?.containers != null) foreach (var container in corpse.containers) RefreshContainer(container);
        }
        private int RefreshItem(Item item)
        {
            if (item == null) return 0;
            return (ApplyIcon(item) ? 1 : 0) + RefreshContainer(item.contents);
        }
        private int RefreshContainer(ItemContainer container)
        {
            int changed = 0;
            if (container?.itemList != null) foreach (var item in container.itemList.ToList()) changed += RefreshItem(item);
            return changed;
        }
        private int RefreshPlayer(BasePlayer player)
        {
            if (player?.inventory == null) return 0;
            return RefreshContainer(player.inventory.containerMain) + RefreshContainer(player.inventory.containerBelt) + RefreshContainer(player.inventory.containerWear);
        }
        private int RefreshKnownItems()
        {
            int changed = 0;
            foreach (var player in BasePlayer.activePlayerList.Concat(BasePlayer.sleepingPlayerList).Distinct()) changed += RefreshPlayer(player);
            foreach (var entity in BaseNetworkable.serverEntities)
            {
                var storage = entity as StorageContainer;
                if (storage != null) changed += RefreshContainer(storage.inventory);
                var corpse = entity as LootableCorpse;
                if (corpse?.containers != null) foreach (var container in corpse.containers) changed += RefreshContainer(container);
                var drop = entity as DroppedItem;
                if (drop != null) changed += RefreshItem(drop.item);
            }
            return changed;
        }
        private static bool Admin(ConsoleSystem.Arg arg) => arg.Connection == null || arg.Connection.authLevel >= 2;
        [ConsoleCommand("servericons.reload")]
        private void ReloadIcons(ConsoleSystem.Arg arg)
        {
            if (!Admin(arg)) return;
            ImportIcons();
            arg.ReplyWith("Icon reload requested; use servericons.status to verify. No gameplay modules reloaded.");
        }
        [ConsoleCommand("servericons.status")]
        private void Status(ConsoleSystem.Arg arg)
        {
            if (!Admin(arg)) return;
            int found = 0, matched = 0;
            foreach (var player in BasePlayer.activePlayerList)
                if (player?.inventory != null)
                    foreach (var container in new[] { player.inventory.containerMain, player.inventory.containerBelt, player.inventory.containerWear })
                        if (container?.itemList != null) foreach (var item in container.itemList)
                        {
                            uint crc = item?.info == null ? 0 : Lookup(item.info.shortname, item.skin);
                            if (crc == 0) continue;
                            found++; if (item.iconImageId == crc) matched++;
                        }
            arg.ReplyWith("ServerItemIcons initialized=" + initialized + " importing=" + importing + " icons=" + icons.Values.Sum(x => x.Count) + "/" + (settings?.Bindings.Count ?? 0) +
                " activeCustomStacks=" + found + " matchingIcons=" + matched + "; client display pending visual verification.");
        }
    }
}
