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
    [Info("ServerItemIcons", "OWALabuy", "0.3.0")]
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
            importing = false; importWork = null;
            // Existing CRCs remain in FileStorage. Keep images already applied to items.
        }
        private void Unload()
        {
            stopped = true; initialized = false; generation++; importWork = null; importing = false; CancelRefresh();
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
        private sealed class IconImport
        {
            public int Token, ReadIndex, BindIndex, Frame = int.MinValue;
            public bool Scheduled, Waiting, Submitted;
            public Binding[] Rows;
            public Plugin Library;
            public readonly Dictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.Ordinal), Urls = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly Dictionary<string, uint> Crcs = new Dictionary<string, uint>(StringComparer.Ordinal);
            public readonly Dictionary<string, Dictionary<ulong, uint>> Loaded = new Dictionary<string, Dictionary<ulong, uint>>(StringComparer.Ordinal);
        }
        private IconImport importWork;
        private double maximumImportMs;
        private int budgetFrame = int.MinValue;
        private double frameSpentMs;
        private bool FrameBudgetAvailable()
        {
            if (budgetFrame != UnityEngine.Time.frameCount) { budgetFrame = UnityEngine.Time.frameCount; frameSpentMs = 0; }
            return frameSpentMs < 2d;
        }
        private bool ActiveImport(IconImport work)
        {
            return !stopped && initialized && ReferenceEquals(importWork, work) && work.Token == generation &&
                ReferenceEquals(ImageLibrary, work.Library) && work.Library != null && work.Library.IsLoaded;
        }
        private void ImportIcons()
        {
            if (stopped || !initialized || settings == null || importing) return;
            if (ImageLibrary == null || !ImageLibrary.IsLoaded) { PrintWarning("ImageLibrary unavailable; existing item icons retained."); return; }
            if (settings.Bindings.Count == 0) { Puts("No custom item bindings configured."); return; }
            var work = new IconImport { Token = ++generation, Rows = settings.Bindings.ToArray(), Library = ImageLibrary };
            importWork = work; importing = true; ScheduleImport(work);
            timer.Once(60f, () => { if (ReferenceEquals(importWork, work) && importing) FailImport(work, "ImageLibrary import timed out; retry servericons.reload when ready."); });
        }
        private void FailImport(IconImport work, string reason)
        {
            if (!ReferenceEquals(importWork, work)) return;
            importWork = null; importing = false; generation++;
            PrintError("Icon import rejected; previous icons retained: " + reason);
        }
        private byte[] ReadIcon(string icon)
        {
            using (var stream = new FileStream(Path.Combine(Interface.Oxide.DataDirectory, Name, "icons", icon + ".png"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length < 33 || stream.Length > 2 * 1024 * 1024) throw new InvalidOperationException("PNG file size limit exceeded");
                byte[] bytes = new byte[(int)stream.Length];
                for (int read = 0; read < bytes.Length;)
                { int count = stream.Read(bytes, read, bytes.Length - read); if (count == 0) throw new EndOfStreamException("Incomplete PNG"); read += count; }
                if (stream.ReadByte() != -1) throw new InvalidOperationException("PNG changed while reading");
                ValidatePng(bytes); return bytes;
            }
        }
        private void ScheduleImport(IconImport work)
        {
            if (!ActiveImport(work) || work.Scheduled || work.Waiting) return;
            work.Scheduled = true; timer.Once(.02f, () => ContinueImport(work));
        }
        private void ContinueImport(IconImport work)
        {
            work.Scheduled = false;
            if (!ActiveImport(work) || work.Waiting) return;
            if (work.Frame == UnityEngine.Time.frameCount || !FrameBudgetAvailable()) { ScheduleImport(work); return; }
            work.Frame = UnityEngine.Time.frameCount;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                for (int scanned = 0; scanned < 32 && work.ReadIndex < work.Rows.Length && (scanned == 0 || frameSpentMs + clock.Elapsed.TotalMilliseconds < 2d); scanned++)
                {
                    var row = work.Rows[work.ReadIndex++];
                    if (work.Aliases.ContainsKey(row.Icon)) continue;
                    byte[] bytes = ReadIcon(row.Icon);
                    string alias = "serveritemicons." + row.Icon + "." + Hash(bytes);
                    work.Aliases.Add(row.Icon, alias);
                    string path = Path.GetFullPath(Path.Combine(Interface.Oxide.DataDirectory, Name, "icons", row.Icon + ".png"));
                    work.Urls.Add(alias, new Uri(path).AbsoluteUri);
                    return; // Never read/hash two files in the same frame.
                }
                if (work.ReadIndex < work.Rows.Length) return;
                if (!work.Submitted)
                {
                    work.Submitted = work.Waiting = true;
                    // ImageLibrary's byte-array API stores the whole batch synchronously.
                    // Its URL path yields through UnityWebRequest, then saves its index once per batch.
                    work.Library.Call("ImportImageList", Name, work.Urls, 0UL, false, new Action(() =>
                    { if (ActiveImport(work) && work.Waiting) { work.Waiting = false; ScheduleImport(work); } }));
                    return;
                }
                for (int scanned = 0; scanned < 32 && work.BindIndex < work.Rows.Length && (scanned == 0 || frameSpentMs + clock.Elapsed.TotalMilliseconds < 2d); scanned++)
                {
                    var row = work.Rows[work.BindIndex++];
                    if (!work.Crcs.TryGetValue(row.Icon, out uint crc))
                    {
                        string alias = work.Aliases[row.Icon];
                        if (!work.Library.Call<bool>("HasImage", alias, 0UL) ||
                            !uint.TryParse(work.Library.Call<string>("GetImage", alias, 0UL, false), out crc) || crc == 0)
                            throw new InvalidOperationException("ImageLibrary did not import " + row.Icon);
                        work.Crcs.Add(row.Icon, crc);
                    }
                    if (!work.Loaded.TryGetValue(row.Shortname, out var skins)) work.Loaded.Add(row.Shortname, skins = new Dictionary<ulong, uint>());
                    skins.Add(row.Skin, crc);
                }
                if (work.BindIndex == work.Rows.Length)
                { icons = work.Loaded; importWork = null; importing = false; BeginWorldRefresh(); }
            }
            catch (Exception error) { FailImport(work, error.Message); }
            finally { frameSpentMs += clock.Elapsed.TotalMilliseconds; maximumImportMs = Math.Max(maximumImportMs, clock.Elapsed.TotalMilliseconds); ScheduleImport(work); }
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
        private void OnItemAddedToContainer(ItemContainer container, Item item) { ApplyIcon(item); }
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
        private readonly Queue<ItemContainer> requestedContainers = new Queue<ItemContainer>();
        private readonly HashSet<ItemContainer> requestedSet = new HashSet<ItemContainer>();
        private IEnumerator<Item> requestedScan, worldScan;
        private ItemContainer requestedContainer;
        private bool refreshScheduled;
        private int refreshFrame = int.MinValue, refreshedItems, skippedContainers;
        private double maximumRefreshMs;
        private void CancelRefresh()
        {
            requestedScan?.Dispose(); worldScan?.Dispose(); requestedScan = worldScan = null;
            requestedContainers.Clear(); requestedSet.Clear(); requestedContainer = null; refreshScheduled = false;
        }
        private void BeginWorldRefresh()
        {
            worldScan?.Dispose(); refreshedItems = skippedContainers = 0;
            worldScan = ScanKnownItems().GetEnumerator(); ScheduleRefresh();
        }
        private void RefreshContainer(ItemContainer container)
        {
            if (stopped || !initialized || container?.itemList == null || requestedSet.Contains(container)) return;
            if (requestedSet.Count >= 256) { skippedContainers++; return; }
            requestedSet.Add(container); requestedContainers.Enqueue(container); ScheduleRefresh();
        }
        private void RefreshPlayer(BasePlayer player)
        {
            if (player?.inventory == null) return;
            RefreshContainer(player.inventory.containerMain); RefreshContainer(player.inventory.containerBelt); RefreshContainer(player.inventory.containerWear);
        }
        private IEnumerable<Item> ScanContainer(ItemContainer container, HashSet<ItemContainer> path, int depth)
        {
            yield return null; // Empty containers and recursive preparation also consume work slots.
            if (container?.itemList == null || !path.Add(container)) yield break;
            if (depth >= 32) { path.Remove(container); skippedContainers++; yield break; }
            var seen = new HashSet<Item>();
            int index = 0, previousCount = container.itemList.Count;
            try
            {
                while (true)
                {
                    if (container.itemList.Count != previousCount) { index = 0; previousCount = container.itemList.Count; }
                    if (index >= container.itemList.Count) break;
                    var item = container.itemList[index];
                    if (item != null && seen.Add(item))
                    {
                        yield return item;
                        if (item.contents != null) foreach (var child in ScanContainer(item.contents, path, depth + 1)) yield return child;
                        if (seen.Count >= 4096 && index + 1 < container.itemList.Count) { skippedContainers++; yield break; }
                    }
                    else yield return null;
                    if (index < container.itemList.Count && ReferenceEquals(container.itemList[index], item)) index++;
                }
            }
            finally { path.Remove(container); }
        }
        private IEnumerable<Item> ScanKnownItems()
        {
            var containers = new List<ItemContainer>();
            foreach (var entity in BaseNetworkable.serverEntities)
            {
                yield return null; // A scene with few items must still yield between unrelated entities.
                containers.Clear();
                var provider = entity as IInventoryProvider;
                if (provider != null) provider.GetAllInventories(containers);
                if (containers.Count > 256) { skippedContainers++; continue; }
                foreach (var container in containers)
                    foreach (var item in ScanContainer(container, new HashSet<ItemContainer>(), 0)) yield return item;
                var drop = entity as DroppedItem;
                if (drop?.item != null)
                {
                    yield return drop.item;
                    if (drop.item.contents != null) foreach (var child in ScanContainer(drop.item.contents, new HashSet<ItemContainer>(), 0)) yield return child;
                }
            }
        }
        private void ScheduleRefresh()
        {
            if (stopped || !initialized || refreshScheduled || worldScan == null && requestedScan == null && requestedContainers.Count == 0) return;
            refreshScheduled = true; timer.Once(.02f, ContinueRefresh);
        }
        private void ContinueRefresh()
        {
            refreshScheduled = false;
            if (stopped || !initialized) { CancelRefresh(); return; }
            if (refreshFrame == UnityEngine.Time.frameCount || !FrameBudgetAvailable()) { ScheduleRefresh(); return; }
            refreshFrame = UnityEngine.Time.frameCount;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                for (int scanned = 0; scanned < 128 && (scanned == 0 || frameSpentMs + clock.Elapsed.TotalMilliseconds < 2d); scanned++)
                {
                    if (requestedScan == null && requestedContainers.Count > 0)
                    { requestedContainer = requestedContainers.Dequeue(); requestedScan = ScanContainer(requestedContainer, new HashSet<ItemContainer>(), 0).GetEnumerator(); }
                    bool world = worldScan != null && (requestedScan == null || scanned % 4 == 0);
                    var scan = world ? worldScan : requestedScan;
                    if (scan == null) break;
                    if (scan.MoveNext()) { if (ApplyIcon(scan.Current)) refreshedItems++; continue; }
                    scan.Dispose();
                    if (world)
                    {
                        worldScan = null;
                        Puts("Imported icons; refreshed " + refreshedItems + " existing stacks; deferred oversized/queued containers=" + skippedContainers + ".");
                    }
                    else { requestedScan = null; requestedSet.Remove(requestedContainer); requestedContainer = null; }
                }
            }
            catch (Exception error) { CancelRefresh(); PrintWarning("Icon refresh interrupted; existing artwork retained, retry servericons.reload: " + error.Message); }
            finally { frameSpentMs += clock.Elapsed.TotalMilliseconds; maximumRefreshMs = Math.Max(maximumRefreshMs, clock.Elapsed.TotalMilliseconds); ScheduleRefresh(); }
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
                " maximumImportMs=" + maximumImportMs.ToString("F2", CultureInfo.InvariantCulture) + " worldRefresh=" + (worldScan != null) + " queuedContainers=" + requestedSet.Count + " deferredContainers=" + skippedContainers + " maximumRefreshMs=" + maximumRefreshMs.ToString("F2", CultureInfo.InvariantCulture) + " activeCustomStacks=" + found + " matchingIcons=" + matched + "; client display pending visual verification.");
        }
    }
}
