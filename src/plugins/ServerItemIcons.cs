using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using HarmonyLib;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;

namespace Oxide.Plugins
{
    [Info("ServerItemIcons", "OWALabuy", "1.1.0")]
    [Description("Local artwork for explicitly registered custom items; reuses ImageLibrary and changes only icon CRCs.")]
    public class ServerItemIcons : RustPlugin
    {
        [PluginReference] private Plugin ImageLibrary;

        private const string PatchId = "owalabuy.serveritemicons";
        private const int MaxBindings = 256;
        private const int MaxPngBytes = 2 * 1024 * 1024;
        private const int RefreshBatchSize = 64;
        private const float RefreshIntervalSeconds = 0.05f;
        private const float ImportTimeoutSeconds = 60f;
        private const ulong ZaoPillsSkinFloor = 9100000000000000001UL;
        private const ulong ZaoPillsSkinCeiling = 9199999999999999999UL;

        private static readonly Regex IconNameRegex = new Regex("^[a-zA-Z0-9_.-]+$", RegexOptions.Compiled);
        private static readonly byte[] PngSignature = { 137, 80, 78, 71, 13, 10, 26, 10 };

        private static ServerItemIcons instance;

        private sealed class Binding
        {
            public string Shortname;
            public ulong Skin;
            [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
            public ulong SkinMax;
            public string Icon;
            public string Label;
        }

        private sealed class SkinRange
        {
            public string Shortname;
            public ulong MinSkin;
            public ulong MaxSkin;
            public uint Crc;
        }

        private sealed class Settings
        {
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<Binding> Bindings = new List<Binding>();
        }

        private Harmony harmony;
        private Settings settings;
        private bool initialized;
        private bool stopped;
        private bool importing;
        private int generation;

        private Dictionary<string, Dictionary<ulong, uint>> icons =
            new Dictionary<string, Dictionary<ulong, uint>>(StringComparer.Ordinal);
        private HashSet<ulong> knownSkins = new HashSet<ulong>();
        private List<SkinRange> skinRanges = new List<SkinRange>();
        private bool HasAnyBindings => knownSkins.Count > 0 || skinRanges.Count > 0;

        private Timer importTimeoutTimer;
        private Timer refreshTimer;
        private List<NetworkableId> refreshEntityIds;
        private int refreshCursor;
        private int refreshedItems;
        private readonly List<ItemContainer> containerBuffer = new List<ItemContainer>();

        #region Config

        protected override void LoadDefaultConfig()
        {
            // Installation uses the reviewed template; an unconfigured plugin owns no items.
            Config.WriteObject(new Settings(), true);
        }

        private static bool OverlapsZaoPillsRange(ulong minSkin, ulong maxSkin) =>
            minSkin <= ZaoPillsSkinCeiling && maxSkin >= ZaoPillsSkinFloor;

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                var candidate = Config.ReadObject<Settings>();
                if (candidate?.Bindings == null || candidate.Bindings.Count > MaxBindings)
                {
                    throw new InvalidOperationException("Invalid bindings list");
                }

                var seen = new HashSet<string>(StringComparer.Ordinal);
                var rangesByShortname = new Dictionary<string, List<KeyValuePair<ulong, ulong>>>(StringComparer.Ordinal);
                for (int i = 0; i < candidate.Bindings.Count; i++)
                {
                    Binding row = candidate.Bindings[i];
                    if (row == null ||
                        string.IsNullOrEmpty(row.Shortname) ||
                        row.Skin == 0 ||
                        (row.SkinMax != 0 && row.SkinMax < row.Skin) ||
                        string.IsNullOrEmpty(row.Icon) ||
                        !IconNameRegex.IsMatch(row.Icon))
                    {
                        throw new InvalidOperationException("Invalid item binding");
                    }

                    ulong maxSkin = row.SkinMax > 0 ? row.SkinMax : row.Skin;

                    // ZaoPills manages its own artwork [9100000000000000001, 9199999999999999999]; never compete for those identities.
                    if (row.Icon.StartsWith("zao.", StringComparison.Ordinal) || OverlapsZaoPillsRange(row.Skin, maxSkin))
                    {
                        throw new InvalidOperationException("ZaoPills identities are managed by ZaoPills");
                    }

                    if (row.SkinMax == 0)
                    {
                        if (!seen.Add(row.Shortname + "/" + row.Skin.ToString(CultureInfo.InvariantCulture)))
                        {
                            throw new InvalidOperationException("Duplicate item binding");
                        }
                    }

                    List<KeyValuePair<ulong, ulong>> existingRanges;
                    if (!rangesByShortname.TryGetValue(row.Shortname, out existingRanges))
                    {
                        existingRanges = new List<KeyValuePair<ulong, ulong>>();
                        rangesByShortname[row.Shortname] = existingRanges;
                    }
                    for (int r = 0; r < existingRanges.Count; r++)
                    {
                        if (row.Skin <= existingRanges[r].Value && maxSkin >= existingRanges[r].Key)
                        {
                            throw new InvalidOperationException("Overlapping item skin binding for " + row.Shortname);
                        }
                    }
                    existingRanges.Add(new KeyValuePair<ulong, ulong>(row.Skin, maxSkin));
                }

                settings = candidate;
            }
            catch (Exception error)
            {
                settings = null;
                PrintError("Icon configuration rejected: " + error.Message);
            }
        }

        #endregion

        #region Lifecycle

        private void Init()
        {
            instance = this;
            if (settings?.Bindings == null || settings.Bindings.Count == 0)
            {
                Unsubscribe(nameof(OnItemAddedToContainer));
                Unsubscribe(nameof(OnItemStacked));
                Unsubscribe(nameof(OnItemCreated));
                Unsubscribe(nameof(OnPlayerConnected));
                Unsubscribe(nameof(OnLootEntity));
            }
        }

        private void OnServerInitialized()
        {
            if (settings?.Bindings == null || settings.Bindings.Count == 0)
            {
                return;
            }

            try
            {
                for (int i = 0; i < settings.Bindings.Count; i++)
                {
                    Binding row = settings.Bindings[i];
                    if (ItemManager.FindItemDefinition(row.Shortname) == null)
                    {
                        throw new InvalidOperationException("Unknown item shortname: " + row.Shortname);
                    }
                }

                harmony = new Harmony(PatchId);
                // Keep native CanStack and other plugins' stack rules intact.
                // Syncing icon CRCs first prevents a stale visual CRC mismatch from blocking a stack.
                harmony.Patch(
                    AccessTools.Method(typeof(Item), "CanStack", new[] { typeof(Item) }),
                    prefix: new HarmonyMethod(typeof(ServerItemIcons), nameof(BeforeCanStack)) { priority = Priority.First });

                initialized = true;
                ImportIcons();
            }
            catch (Exception error)
            {
                harmony?.UnpatchAll(PatchId);
                harmony = null;
                initialized = false;
                PrintError("Icon initialization failed: " + error.Message);
            }
        }

        private void OnPluginLoaded(Plugin plugin)
        {
            if (plugin?.Name == "ImageLibrary" && initialized)
            {
                NextTick(ImportIcons);
            }
        }

        private void OnPluginUnloaded(Plugin plugin)
        {
            if (plugin?.Name != "ImageLibrary")
            {
                return;
            }

            CancelImport();
            // Existing CRCs remain in FileStorage; keep images already applied to items.
        }

        private void Unload()
        {
            stopped = true;
            initialized = false;
            try
            {
                try
                {
                    CancelImport();
                }
                catch (Exception ex)
                {
                    PrintError("Error cancelling icon import during Unload: " + ex.Message);
                }

                try
                {
                    CancelRefresh();
                }
                catch (Exception ex)
                {
                    PrintError("Error cancelling world refresh during Unload: " + ex.Message);
                }
            }
            finally
            {
                if (harmony != null)
                {
                    try
                    {
                        harmony.UnpatchAll(PatchId);
                    }
                    catch (Exception ex)
                    {
                        PrintError("Error unpatching ServerItemIcons Harmony hooks: " + ex.Message);
                    }
                    harmony = null;
                }

                if (instance == this)
                {
                    instance = null;
                }
            }
        }

        #endregion

        #region Import & World Refresh

        private void CancelImport()
        {
            generation++;
            importing = false;
            importTimeoutTimer?.Destroy();
            importTimeoutTimer = null;
        }

        private void CancelRefresh()
        {
            refreshTimer?.Destroy();
            refreshTimer = null;
            refreshEntityIds = null;
            refreshCursor = 0;
        }

        private void ImportIcons()
        {
            if (stopped || !initialized || settings == null || importing)
            {
                return;
            }

            if (ImageLibrary == null || !ImageLibrary.IsLoaded)
            {
                PrintWarning("ImageLibrary unavailable; existing item icons retained.");
                return;
            }

            if (settings.Bindings.Count == 0)
            {
                Puts("No custom item bindings configured.");
                return;
            }

            int token = ++generation;
            Plugin library = ImageLibrary;
            var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
            var urls = new Dictionary<string, string>(StringComparer.Ordinal);
            Binding[] rows = settings.Bindings.ToArray();

            try
            {
                string iconsDir = Path.Combine(Interface.Oxide.DataDirectory, Name, "icons");
                for (int i = 0; i < rows.Length; i++)
                {
                    string iconName = rows[i].Icon;
                    if (aliases.ContainsKey(iconName))
                    {
                        continue;
                    }

                    string filePath = Path.GetFullPath(Path.Combine(iconsDir, iconName + ".png"));
                    byte[] bytes = ReadAndValidatePng(filePath);
                    string alias = "serveritemicons." + iconName + "." + ComputeSha256Hex(bytes);
                    aliases[iconName] = alias;
                    urls[alias] = new Uri(filePath).AbsoluteUri;
                }
            }
            catch (Exception error)
            {
                PrintError("Icon import rejected; previous icons retained: " + error.Message);
                return;
            }

            importing = true;
            importTimeoutTimer?.Destroy();
            importTimeoutTimer = timer.Once(ImportTimeoutSeconds, () =>
            {
                if (!stopped && importing && token == generation)
                {
                    CancelImport();
                    PrintError("Icon import rejected; previous icons retained: ImageLibrary import timed out; retry servericons.reload when ready.");
                }
            });

            library.Call("ImportImageList", Name, urls, 0UL, false, new Action(() =>
            {
                CompleteImport(token, library, rows, aliases);
            }));
        }

        private void CompleteImport(int token, Plugin library, Binding[] rows, Dictionary<string, string> aliases)
        {
            if (stopped || !initialized || !importing || token != generation ||
                !ReferenceEquals(ImageLibrary, library) || library == null || !library.IsLoaded)
            {
                return;
            }

            importTimeoutTimer?.Destroy();
            importTimeoutTimer = null;

            try
            {
                var crcByIcon = new Dictionary<string, uint>(StringComparer.Ordinal);
                var loadedIcons = new Dictionary<string, Dictionary<ulong, uint>>(StringComparer.Ordinal);
                var loadedSkins = new HashSet<ulong>();
                var loadedRanges = new List<SkinRange>();

                for (int i = 0; i < rows.Length; i++)
                {
                    Binding row = rows[i];
                    uint crc;
                    if (!crcByIcon.TryGetValue(row.Icon, out crc))
                    {
                        string alias = aliases[row.Icon];
                        if (!library.Call<bool>("HasImage", alias, 0UL) ||
                            !uint.TryParse(library.Call<string>("GetImage", alias, 0UL, false), NumberStyles.None, CultureInfo.InvariantCulture, out crc) ||
                            crc == 0)
                        {
                            throw new InvalidOperationException("ImageLibrary did not import " + row.Icon);
                        }
                        crcByIcon[row.Icon] = crc;
                    }

                    if (row.SkinMax > row.Skin)
                    {
                        loadedRanges.Add(new SkinRange
                        {
                            Shortname = row.Shortname,
                            MinSkin = row.Skin,
                            MaxSkin = row.SkinMax,
                            Crc = crc
                        });
                    }
                    else
                    {
                        Dictionary<ulong, uint> skins;
                        if (!loadedIcons.TryGetValue(row.Shortname, out skins))
                        {
                            skins = new Dictionary<ulong, uint>();
                            loadedIcons[row.Shortname] = skins;
                        }
                        skins[row.Skin] = crc;
                        loadedSkins.Add(row.Skin);
                    }
                }

                icons = loadedIcons;
                knownSkins = loadedSkins;
                skinRanges = loadedRanges;
                importing = false;
                BeginWorldRefresh();
            }
            catch (Exception error)
            {
                CancelImport();
                PrintError("Icon import rejected; previous icons retained: " + error.Message);
            }
        }

        private void BeginWorldRefresh()
        {
            CancelRefresh();
            refreshedItems = 0;
            refreshCursor = 0;

            // Snapshot IDs synchronously; never hold a live serverEntities enumerator across frames.
            refreshEntityIds = new List<NetworkableId>(2048);
            foreach (BaseNetworkable entity in BaseNetworkable.serverEntities)
            {
                if (entity == null || entity.IsDestroyed || entity.net == null)
                {
                    continue;
                }

                if (entity is IInventoryProvider || entity is DroppedItem)
                {
                    refreshEntityIds.Add(entity.net.ID);
                }
            }

            if (refreshEntityIds.Count == 0)
            {
                refreshEntityIds = null;
                Puts("Imported icons; refreshed 0 existing stacks.");
                return;
            }

            refreshTimer = timer.Every(RefreshIntervalSeconds, StepWorldRefresh);
        }

        private void StepWorldRefresh()
        {
            if (stopped || !initialized || refreshEntityIds == null)
            {
                CancelRefresh();
                return;
            }

            int end = Math.Min(refreshCursor + RefreshBatchSize, refreshEntityIds.Count);
            while (refreshCursor < end)
            {
                BaseNetworkable entity = BaseNetworkable.serverEntities.Find(refreshEntityIds[refreshCursor++]);
                if (entity == null || entity.IsDestroyed)
                {
                    continue;
                }

                var provider = entity as IInventoryProvider;
                if (provider != null)
                {
                    containerBuffer.Clear();
                    provider.GetAllInventories(containerBuffer);
                    for (int i = 0; i < containerBuffer.Count; i++)
                    {
                        refreshedItems += ApplyContainer(containerBuffer[i], 0);
                    }
                }

                var drop = entity as DroppedItem;
                if (drop?.item != null)
                {
                    if (ApplyIcon(drop.item))
                    {
                        refreshedItems++;
                    }
                    if (drop.item.contents != null)
                    {
                        refreshedItems += ApplyContainer(drop.item.contents, 1);
                    }
                }
            }

            if (refreshCursor >= refreshEntityIds.Count)
            {
                int total = refreshedItems;
                CancelRefresh();
                Puts("Imported icons; refreshed " + total + " existing stacks.");
            }
        }

        private int ApplyContainer(ItemContainer container, int depth)
        {
            if (container?.itemList == null || depth > 8)
            {
                return 0;
            }

            int updated = 0;
            for (int i = 0; i < container.itemList.Count; i++)
            {
                Item item = container.itemList[i];
                if (item == null)
                {
                    continue;
                }

                if (ApplyIcon(item))
                {
                    updated++;
                }

                if (item.contents != null)
                {
                    updated += ApplyContainer(item.contents, depth + 1);
                }
            }

            return updated;
        }

        private void RefreshPlayer(BasePlayer player)
        {
            if (stopped || !initialized || player?.inventory == null || !HasAnyBindings)
            {
                return;
            }

            ApplyContainer(player.inventory.containerMain, 0);
            ApplyContainer(player.inventory.containerBelt, 0);
            ApplyContainer(player.inventory.containerWear, 0);
        }

        private static byte[] ReadAndValidatePng(string filePath)
        {
            byte[] bytes;
            using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length < 33 || stream.Length > MaxPngBytes)
                {
                    throw new InvalidOperationException("PNG file size limit exceeded");
                }

                bytes = new byte[(int)stream.Length];
                int offset = 0;
                while (offset < bytes.Length)
                {
                    int read = stream.Read(bytes, offset, bytes.Length - offset);
                    if (read == 0)
                    {
                        throw new EndOfStreamException("Incomplete PNG");
                    }
                    offset += read;
                }
            }

            for (int i = 0; i < PngSignature.Length; i++)
            {
                if (bytes[i] != PngSignature[i])
                {
                    throw new InvalidOperationException("Invalid PNG signature");
                }
            }

            if (BigEndian(bytes, 8) != 13 ||
                bytes[12] != 73 || bytes[13] != 72 || bytes[14] != 68 || bytes[15] != 82)
            {
                throw new InvalidOperationException("Invalid PNG IHDR chunk");
            }

            uint width = BigEndian(bytes, 16);
            uint height = BigEndian(bytes, 20);
            if (width == 0 || height == 0 || width > 512 || height > 512 || bytes[24] != 8 || bytes[25] != 6)
            {
                throw new InvalidOperationException("Expected 8-bit RGBA PNG no larger than 512x512");
            }

            return bytes;
        }

        private static uint BigEndian(byte[] data, int offset) =>
            ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16) | ((uint)data[offset + 2] << 8) | data[offset + 3];

        private static string ComputeSha256Hex(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", string.Empty).ToLowerInvariant();
            }
        }

        #endregion

        #region Icon Lookup, API & Hooks

        private uint Lookup(string shortname, ulong skin)
        {
            if (skin == 0 || !HasAnyBindings || string.IsNullOrEmpty(shortname))
            {
                return 0;
            }

            if (knownSkins.Contains(skin))
            {
                Dictionary<ulong, uint> skins;
                uint crc;
                if (icons.TryGetValue(shortname, out skins) && skins.TryGetValue(skin, out crc))
                {
                    return crc;
                }
            }

            for (int i = 0; i < skinRanges.Count; i++)
            {
                SkinRange range = skinRanges[i];
                if (skin >= range.MinSkin && skin <= range.MaxSkin &&
                    string.Equals(range.Shortname, shortname, StringComparison.Ordinal))
                {
                    return range.Crc;
                }
            }

            return 0;
        }

        private bool ApplyIcon(Item item)
        {
            if (!initialized || item == null || item.skin == 0 || !HasAnyBindings || item.info == null)
            {
                return false;
            }

            uint crc = Lookup(item.info.shortname, item.skin);
            if (crc == 0 || item.iconImageId == crc)
            {
                return false;
            }

            item.iconImageId = crc;
            item.MarkDirty();
            return true;
        }

        [HookMethod("GetIcon")]
        private string GetIcon(string shortname, ulong skin)
        {
            uint crc = Lookup(shortname, skin);
            return crc == 0 ? null : crc.ToString(CultureInfo.InvariantCulture);
        }

        [HarmonyPriority(Priority.First)]
        private static void BeforeCanStack(Item __instance, Item item)
        {
            ServerItemIcons plugin = instance;
            if (plugin == null || !plugin.initialized || !plugin.HasAnyBindings)
            {
                return;
            }

            if (__instance != null && __instance.skin != 0)
            {
                plugin.ApplyIcon(__instance);
            }
            if (item != null && item.skin != 0)
            {
                plugin.ApplyIcon(item);
            }
        }

        private void OnItemAddedToContainer(ItemContainer container, Item item) => ApplyIcon(item);

        private void OnItemStacked(Item target, Item source, ItemContainer container, int amount) => ApplyIcon(target);

        private void OnItemCreated(Item item) => ApplyIcon(item);

        private void OnPlayerConnected(BasePlayer player)
        {
            if (stopped || !initialized || player == null || !HasAnyBindings)
            {
                return;
            }

            NextTick(() => RefreshPlayer(player));
        }

        private void OnLootEntity(BasePlayer player, BaseEntity entity)
        {
            if (stopped || !initialized || entity == null || !HasAnyBindings)
            {
                return;
            }

            var storage = entity as StorageContainer;
            if (storage != null)
            {
                ApplyContainer(storage.inventory, 0);
                return;
            }

            var corpse = entity as LootableCorpse;
            if (corpse?.containers != null)
            {
                for (int i = 0; i < corpse.containers.Length; i++)
                {
                    ApplyContainer(corpse.containers[i], 0);
                }
            }
        }

        #endregion

        #region Admin Commands

        private static bool IsAdmin(ConsoleSystem.Arg arg) =>
            arg.Connection == null || arg.Connection.authLevel >= 2;

        [ConsoleCommand("servericons.reload")]
        private void ReloadIcons(ConsoleSystem.Arg arg)
        {
            if (!IsAdmin(arg))
            {
                return;
            }

            ImportIcons();
            arg.ReplyWith("Icon reload requested; use servericons.status to verify. No gameplay modules reloaded.");
        }

        [ConsoleCommand("servericons.status")]
        private void Status(ConsoleSystem.Arg arg)
        {
            if (!IsAdmin(arg))
            {
                return;
            }

            int loadedCount = skinRanges.Count;
            foreach (var pair in icons)
            {
                loadedCount += pair.Value.Count;
            }

            int found = 0;
            int matched = 0;
            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                if (player?.inventory == null)
                {
                    continue;
                }

                CountContainer(player.inventory.containerMain, ref found, ref matched);
                CountContainer(player.inventory.containerBelt, ref found, ref matched);
                CountContainer(player.inventory.containerWear, ref found, ref matched);
            }

            arg.ReplyWith(
                "ServerItemIcons initialized=" + initialized +
                " importing=" + importing +
                " icons=" + loadedCount + "/" + (settings?.Bindings.Count ?? 0) +
                " worldRefresh=" + (refreshEntityIds != null) +
                " activeCustomStacks=" + found +
                " matchingIcons=" + matched);
        }

        private void CountContainer(ItemContainer container, ref int found, ref int matched)
        {
            if (container?.itemList == null)
            {
                return;
            }

            for (int i = 0; i < container.itemList.Count; i++)
            {
                Item item = container.itemList[i];
                if (item?.info == null || item.skin == 0)
                {
                    continue;
                }

                uint crc = Lookup(item.info.shortname, item.skin);
                if (crc == 0)
                {
                    continue;
                }

                found++;
                if (item.iconImageId == crc)
                {
                    matched++;
                }
            }
        }

        #endregion
    }
}
