// The original spawn placement offset was adapted from Spawn Heli 3.2.2
// by SpooksAU (Apache-2.0). See PortableMini.NOTICE.md.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using Oxide.Core;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Portable Mini", "OWALabuy", "0.4.2")]
    [Description("Personal minicopters with owner recall and persistent stowed contents.")]
    public class PortableMini : RustPlugin
    {
        private const string Prefab = "assets/content/vehicles/minicopter/minicopter.entity.prefab";
        private const float PollSeconds = 1f;
        private static readonly FieldInfo ThrustField = typeof(BaseHelicopter).GetField("engineThrustMax", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo ControllerField = typeof(PlayerHelicopter).GetField("engineController", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo StartupField = typeof(VehicleEngineController<PlayerHelicopter>).GetField("engineStartupTime", BindingFlags.Instance | BindingFlags.NonPublic);

        private sealed class Settings
        {
            [JsonProperty("Allow players to use /mini")]
            public bool Enabled = true;

            [JsonProperty("Fuel granted on first successful summon per map wipe")]
            public int FirstSummonFuel = 500;

            [JsonProperty("Seconds after the last rider exits before stowing")]
            public float StowSeconds = 30f;

            [JsonProperty("Personal minicopter thrust multiplier (1.0 = vanilla)")]
            public float ThrustMultiplier = 1.25f;

            [JsonProperty("Personal minicopter engine startup seconds (vanilla = 5)")]
            public float EngineStartupSeconds = 1.5f;
        }

        private sealed class ItemState
        {
            public int Id;
            public int Amount;
            public int Position;
            public ulong Skin;
            public float Condition;
            public float MaxCondition;
            public float Fuel;
            public int BlueprintTarget;
            public string Name;
            public string Text;
            public int Flags;
            public int DataInt;
            public float DataFloat;
            public List<ItemState> Contents;
        }

        private sealed class ContainerState
        {
            public string Key;
            public List<ItemState> Items = new List<ItemState>();
        }

        private sealed class MiniState
        {
            public bool GiftClaimed;
            public bool InWorld;
            public ulong LastEntityId;
            public ulong Skin;
            public float Health;
            public List<ContainerState> Containers = new List<ContainerState>();
        }

        private sealed class SaveData
        {
            public string WipeId, Epoch;
            public long Sequence;
            public Dictionary<ulong, int> StowPreferences = new Dictionary<ulong, int>();
            public Dictionary<ulong, MiniState> Players = new Dictionary<ulong, MiniState>();
        }

        private Settings settings;
        private SaveData data;
        private readonly Dictionary<ulong, Minicopter> live = new Dictionary<ulong, Minicopter>();
        // BEGIN MINI POLL STATE
        private readonly LinkedList<ulong> pollOwners = new LinkedList<ulong>();
        private readonly Dictionary<ulong, LinkedListNode<ulong>> pollOwnerNodes = new Dictionary<ulong, LinkedListNode<ulong>>();
        private int pollRemaining;
        private bool pollScheduled, stopping;
        // END MINI POLL STATE
        private void TrackMini(ulong owner, Minicopter mini)
        {
            live[owner] = mini;
            if (!pollOwnerNodes.ContainsKey(owner)) pollOwnerNodes.Add(owner, pollOwners.AddLast(owner));
        }
        private void UntrackMini(ulong owner)
        {
            live.Remove(owner);
            if (pollOwnerNodes.TryGetValue(owner, out var node)) { pollOwners.Remove(node); pollOwnerNodes.Remove(owner); }
        }
        private void ClearMinis()
        { live.Clear(); pollOwners.Clear(); pollOwnerNodes.Clear(); pollRemaining = 0; }
        private readonly Dictionary<ulong, float> emptySince = new Dictionary<ulong, float>();
        private readonly HashSet<ulong> intentionalKills = new HashSet<ulong>();
        private readonly HashSet<ulong> ambiguousOwners = new HashSet<ulong>();
        private bool serverReady;
        private bool flightTuningWarningLogged;
        private float vanillaThrust;

        protected override void LoadDefaultConfig()
        {
            settings = new Settings();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<Settings>() ?? new Settings();
                if (settings.FirstSummonFuel < 0 || !ValidStowSeconds(settings.StowSeconds) ||
                    float.IsNaN(settings.ThrustMultiplier) || float.IsInfinity(settings.ThrustMultiplier) ||
                    settings.ThrustMultiplier < 1f || settings.ThrustMultiplier > 1.5f ||
                    float.IsNaN(settings.EngineStartupSeconds) || float.IsInfinity(settings.EngineStartupSeconds) ||
                    settings.EngineStartupSeconds < 0.5f || settings.EngineStartupSeconds > 5f)
                    throw new Exception("Fuel must be nonnegative, stow delay 1-3600 seconds, thrust multiplier 1.0-1.5 and engine startup 0.5-5 seconds.");
            }
            catch (Exception e)
            {
                PrintError("Invalid PortableMini config: " + e.Message);
                settings = new Settings { Enabled = false };
            }
        }

        protected override void SaveConfig() => Config.WriteObject(settings, true);

        private string dataPath;
        private RecordJournal stateJournal;
        private bool storageFailed;
        private void ValidateMiniData()
        {
            if (data == null || data.Players == null || data.StowPreferences == null || data.Sequence < 0) throw new InvalidDataException("Invalid aircraft data.");
            foreach (var pair in data.Players)
                if (pair.Key == 0 || pair.Value == null || pair.Value.Containers == null) throw new InvalidDataException("Invalid aircraft owner/state.");
            foreach (var pair in data.StowPreferences)
                if (pair.Key == 0 || !ValidStowSeconds(pair.Value)) throw new InvalidDataException("Invalid stow preference.");
        }
        private void ReplayMiniRecord(string key, Newtonsoft.Json.Linq.JToken value)
        {
            if (key.Length < 3 || key[1] != ':' || !ulong.TryParse(key.Substring(2), NumberStyles.None, CultureInfo.InvariantCulture, out ulong owner) || owner == 0)
                throw new InvalidDataException("Invalid aircraft journal key.");
            bool missing = value == null || value.Type == Newtonsoft.Json.Linq.JTokenType.Null;
            if (key[0] == 'p') { if (missing) data.Players.Remove(owner); else data.Players[owner] = value.ToObject<MiniState>(); }
            else if (key[0] == 's') { if (missing) data.StowPreferences.Remove(owner); else data.StowPreferences[owner] = value.ToObject<int>(); }
            else throw new InvalidDataException("Unknown aircraft journal key.");
        }
        private void OpenMiniJournal()
        {
            ValidateMiniData();
            string path = Path.ChangeExtension(dataPath, ".journal");
            if (string.IsNullOrEmpty(data.Epoch))
            {
                if (data.Sequence != 0 || File.Exists(path) && new FileInfo(path).Length != 0) throw new InvalidDataException("Unbound aircraft journal.");
                data.Epoch = Guid.NewGuid().ToString("N"); WriteMiniSnapshot(0);
            }
            if (!Guid.TryParseExact(data.Epoch, "N", out _)) throw new InvalidDataException("Invalid aircraft epoch.");
            stateJournal = new RecordJournal(path, data.Epoch, data.Sequence, ReplayMiniRecord);
            ValidateMiniData(); stateJournal.Checkpoint(WriteMiniSnapshot);
        }
        private void Init()
        {
            RegisterMessages();
            try
            {
                dataPath = Path.Combine(Interface.Oxide.DataDirectory, Name + ".json");
                data = File.Exists(dataPath) ? JsonConvert.DeserializeObject<SaveData>(File.ReadAllText(dataPath)) : new SaveData();
                OpenMiniJournal();
            }
            catch (Exception e)
            {
                storageFailed = true; data = null;
                PrintError("Unable to read aircraft data; /mini disabled to prevent item loss: " + e);
            }
        }

        private void OnServerInitialized()
        {
            if (data == null) return;
            if (data.WipeId != SaveRestore.WipeId)
            {
                data = new SaveData { WipeId = SaveRestore.WipeId, Epoch = data.Epoch, StowPreferences = data.StowPreferences };
                if (!SaveDataNow(0, true)) return;
            }

            // After a restart the same world entity may still exist. Prefer the world entity
            // over the last crash-recovery snapshot so it cannot be instantiated twice.
            var candidates = new Dictionary<ulong, List<Minicopter>>();
            foreach (var networkable in BaseNetworkable.serverEntities)
            {
                var mini = networkable as Minicopter;
                if (mini == null || mini.IsDestroyed) continue;
                MiniState state;
                if (!data.Players.TryGetValue(mini.OwnerID, out state) || state.LastEntityId == 0) continue;
                List<Minicopter> list;
                if (!candidates.TryGetValue(mini.OwnerID, out list)) candidates[mini.OwnerID] = list = new List<Minicopter>();
                list.Add(mini);
            }
            bool reconciled = false;
            foreach (var pair in candidates)
            {
                MiniState state = data.Players[pair.Key];
                Minicopter match = null;
                foreach (var candidate in pair.Value)
                    if (candidate.net != null && candidate.net.ID.Value == state.LastEntityId) match = candidate;
                if (match == null && state.InWorld && pair.Value.Count == 1) match = pair.Value[0];
                if (match == null)
                {
                    if (state.InWorld)
                    {
                        ambiguousOwners.Add(pair.Key);
                        PrintWarning("Multiple candidate minicopters for owner " + pair.Key + "; /mini disabled until resolved.");
                    }
                    continue;
                }
                TrackMini(pair.Key, match);
                ApplyFlightTuning(match);
                state.InWorld = true;
                if (state.LastEntityId != match.net.ID.Value)
                {
                    state.LastEntityId = match.net.ID.Value;
                    reconciled = true;
                }
            }
            if (reconciled && !SaveDataNow(0, true)) return;
            serverReady = true;
            timer.Every(PollSeconds, PollAircraft);
        }

        private void OnNewSave(string filename)
        {
            if (data == null) return;
            data = new SaveData { WipeId = SaveRestore.WipeId, Epoch = data.Epoch, StowPreferences = data.StowPreferences };
            ClearMinis();
            emptySince.Clear();
            SaveDataNow(0, true);
        }

        private static bool SameMiniItems(List<ItemState> a, List<ItemState> b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                var x = a[i]; var y = b[i];
                if (x == null || y == null) return false;
                if (x.Id != y.Id || x.Amount != y.Amount || x.Position != y.Position || x.Skin != y.Skin ||
                    !x.Condition.Equals(y.Condition) || !x.MaxCondition.Equals(y.MaxCondition) || !x.Fuel.Equals(y.Fuel) ||
                    x.BlueprintTarget != y.BlueprintTarget || x.Name != y.Name || x.Text != y.Text || x.Flags != y.Flags ||
                    x.DataInt != y.DataInt || !x.DataFloat.Equals(y.DataFloat) || !SameMiniItems(x.Contents, y.Contents)) return false;
            }
            return true;
        }
        private static bool SameMiniCapture(MiniState a, MiniState b)
        {
            if (a.Skin != b.Skin || !a.Health.Equals(b.Health) || a.Containers == null || b.Containers == null || a.Containers.Count != b.Containers.Count) return false;
            for (int i = 0; i < a.Containers.Count; i++)
                if (a.Containers[i] == null || b.Containers[i] == null || a.Containers[i].Key != b.Containers[i].Key || !SameMiniItems(a.Containers[i].Items, b.Containers[i].Items)) return false;
            return true;
        }
        private bool CommitMiniCaptures(Dictionary<string, object> batch)
        {
            if (batch.Count == 0) return true;
            try { stateJournal.Append(batch); batch.Clear(); return true; }
            catch (Exception e) { storageFailed = true; serverReady = false; PrintError("Aircraft capture save failed: " + e); return false; }
        }
        private void OnServerSave() => SaveActiveMiniCaptures();
        private void SaveActiveMiniCaptures(bool force = false)
        {
            if (data == null || storageFailed || stateJournal == null) return;
            bool snapshot = force || stateJournal.Bytes >= 4L * 1024 * 1024;
            var batch = new Dictionary<string, object>(); int batchBytes = 512;
            foreach (var pair in live)
            {
                if (pair.Value == null || pair.Value.IsDestroyed) continue;
                MiniState state;
                if (!data.Players.TryGetValue(pair.Key, out state)) continue;
                var captured = new MiniState(); Capture(pair.Value, captured);
                if (SameMiniCapture(state, captured)) continue;
                state.Skin = captured.Skin; state.Health = captured.Health; state.Containers = captured.Containers;
                if (snapshot) continue;
                var frozen = Newtonsoft.Json.Linq.JToken.FromObject(state);
                int bytes = Encoding.UTF8.GetByteCount(frozen.ToString(Formatting.None)) + 128;
                if (bytes + 512 > 512 * 1024) { snapshot = true; batch.Clear(); continue; }
                if (batch.Count >= 64 || batchBytes + bytes > 512 * 1024)
                {
                    if (!CommitMiniCaptures(batch)) return;
                    if (stateJournal.Bytes >= 4L * 1024 * 1024) { snapshot = true; continue; }
                    batchBytes = 512;
                }
                string owner = pair.Key.ToString(CultureInfo.InvariantCulture);
                batch.Add("p:" + owner, frozen);
                batch.Add("s:" + owner, data.StowPreferences.TryGetValue(pair.Key, out var seconds) ? (object)seconds : null);
                batchBytes += bytes;
            }
            if (snapshot) SaveDataNow(0, true);
            else if (CommitMiniCaptures(batch) && stateJournal.Bytes >= 4L * 1024 * 1024) SaveDataNow(0, true);
        }

        private void Unload()
        {
            stopping = true; pollRemaining = 0;
            // Leave active aircraft in the world on plugin reload. Server saves preserve them.
            SaveActiveMiniCaptures(true);
        }

        [ChatCommand("mini")]
        private void MiniCommand(BasePlayer player, string command, string[] args)
        {
            if (player == null || !player.IsConnected || player.IsNpc) return;
            if (!serverReady || data == null || !settings.Enabled) { Say(player, "Unavailable"); return; }
            if (args != null && args.Length != 0)
            {
                StowTimeCommand(player, args);
                return;
            }
            if (ambiguousOwners.Contains(player.userID)) { Say(player, "Unavailable"); return; }

            Minicopter current;
            live.TryGetValue(player.userID, out current);
            if (current != null && current.IsDestroyed)
            {
                UntrackMini(player.userID);
                current = null;
            }

            Vector3 position;
            Quaternion rotation;
            GetPlacement(player, out position, out rotation);

            if (current != null)
            {
                Recall(player, current, position, rotation);
                return;
            }

            MiniState state;
            if (!data.Players.TryGetValue(player.userID, out state))
                data.Players[player.userID] = state = new MiniState();
            bool previousGift = state.GiftClaimed;
            bool previousInWorld = state.InWorld;
            ulong previousId = state.LastEntityId;
            ulong previousSkin = state.Skin;
            float previousHealth = state.Health;
            var previousContainers = state.Containers;

            var mini = GameManager.server.CreateEntity(Prefab, position, rotation) as Minicopter;
            if (mini == null) { Say(player, "Unavailable"); return; }
            mini.OwnerID = player.userID;
            mini.Spawn();
            ApplyFlightTuning(mini);
            if (!Restore(mini, state))
            {
                KillIntentionally(mini);
                Say(player, "RestoreFailed");
                return;
            }

            if (!state.GiftClaimed)
            {
                var fuel = mini.GetFuelSystem() as EntityFuelSystem;
                var tank = fuel == null ? null : fuel.GetFuelContainer();
                if (tank == null || tank.inventory == null || !GrantFuel(tank, settings.FirstSummonFuel))
                {
                    KillIntentionally(mini);
                    Say(player, "FuelFailed");
                    return;
                }
                state.GiftClaimed = true;
            }

            Capture(mini, state);
            state.InWorld = true;
            state.LastEntityId = mini.net.ID.Value;
            if (!SaveDataNow(player.userID))
            {
                // Do not expose a newly fueled aircraft if its entitlement was not durably saved.
                KillIntentionally(mini);
                state.GiftClaimed = previousGift;
                state.InWorld = previousInWorld;
                state.LastEntityId = previousId;
                state.Skin = previousSkin;
                state.Health = previousHealth;
                state.Containers = previousContainers;
                Say(player, "Unavailable");
                return;
            }
            TrackMini(player.userID, mini);
            MountDriver(player, mini);
            Say(player, "Ready");
            Say(player, "StowTime", StowSecondsFor(player.userID));
        }

        private static bool ValidStowSeconds(float seconds) =>
            !float.IsNaN(seconds) && !float.IsInfinity(seconds) && seconds >= 1f && seconds <= 3600f;

        private float StowSecondsFor(ulong ownerId)
        {
            int seconds;
            return data.StowPreferences.TryGetValue(ownerId, out seconds) && ValidStowSeconds(seconds)
                ? seconds : settings.StowSeconds;
        }

        // Menu adapters always use the connected player's identity and the same storage path.
        private object GetServerMenuState(BasePlayer player)
        {
            if (player == null || !player.IsConnected || player.IsNpc || !serverReady ||
                data == null || !settings.Enabled || ambiguousOwners.Contains(player.userID)) return null;
            return new Dictionary<string, object>
            {
                ["Seconds"] = StowSecondsFor(player.userID),
                ["UsesDefault"] = !data.StowPreferences.ContainsKey(player.userID)
            };
        }

        private bool SetServerMenuStowTime(BasePlayer player, string value)
        {
            if (GetServerMenuState(player) == null) return false;
            int seconds = 0;
            bool reset = value == "reset";
            if (!reset && (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) ||
                !ValidStowSeconds(seconds))) return false;
            return SetStowPreference(player, reset, seconds);
        }

        private void StowTimeCommand(BasePlayer player, string[] args)
        {
            if (!string.Equals(args[0], "time", StringComparison.OrdinalIgnoreCase) || args.Length > 2)
            {
                Say(player, "TimeUsage");
                return;
            }
            if (args.Length == 1)
            {
                Say(player, "StowTime", StowSecondsFor(player.userID));
                return;
            }
            bool reset = string.Equals(args[1], "reset", StringComparison.OrdinalIgnoreCase);
            int seconds = 0;
            if (!reset && (!int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out seconds)
                           || !ValidStowSeconds(seconds)))
            {
                Say(player, "TimeUsage");
                return;
            }
            SetStowPreference(player, reset, seconds);
        }

        private bool SetStowPreference(BasePlayer player, bool reset, int seconds)
        {
            int previous;
            bool hadPrevious = data.StowPreferences.TryGetValue(player.userID, out previous);
            if (reset) data.StowPreferences.Remove(player.userID);
            else data.StowPreferences[player.userID] = seconds;
            if (!SaveDataNow(player.userID))
            {
                if (hadPrevious) data.StowPreferences[player.userID] = previous;
                else data.StowPreferences.Remove(player.userID);
                Say(player, "TimeSaveFailed");
                return false;
            }
            Minicopter mini;
            if (live.TryGetValue(player.userID, out mini) && mini != null && !mini.IsDestroyed && !mini.AnyMounted())
                emptySince[player.userID] = Time.realtimeSinceStartup;
            else emptySince.Remove(player.userID);
            Say(player, "TimeSaved", StowSecondsFor(player.userID));
            return true;
        }

        private void Recall(BasePlayer owner, Minicopter mini, Vector3 position, Quaternion rotation)
        {
            // Take all riders off at the old location, even when another player drives.
            // Fall damage is intentional and follows normal game rules.
            var riders = new List<BasePlayer>();
            mini.GetMountedPlayers(riders);
            foreach (var rider in riders)
            {
                if (rider == null) continue;
                var seat = rider.GetMounted();
                if (seat != null) seat.DismountPlayer(rider, true);
                rider.EnsureDismounted();
            }
            if (owner.isMounted) owner.GetMounted()?.DismountPlayer(owner, true);

            emptySince.Remove(owner.userID);
            mini.rigidBody.linearVelocity = Vector3.zero;
            mini.rigidBody.angularVelocity = Vector3.zero;
            mini.transform.SetPositionAndRotation(position, rotation);
            mini.rigidBody.WakeUp();
            mini.timeSinceLastPush = 0f;
            mini.UpdateNetworkGroup();
            SendNetworkUpdateTree(mini);
            MountDriver(owner, mini);
            Say(owner, "Recalled");
            Say(owner, "StowTime", StowSecondsFor(owner.userID));
        }

        private static void SendNetworkUpdateTree(BaseEntity entity)
        {
            entity.SendNetworkUpdateImmediate();
            foreach (var child in entity.children) SendNetworkUpdateTree(child);
        }

        private void PollAircraft()
        {
            if (stopping || !serverReady || pollScheduled || pollRemaining > 0) return;
            pollRemaining = pollOwners.Count; SchedulePoll();
        }
        private void SchedulePoll()
        {
            if (stopping || !serverReady || pollScheduled || pollRemaining <= 0) return;
            pollScheduled = true; timer.Once(.02f, ContinuePoll);
        }
        private void ContinuePoll()
        {
            pollScheduled = false;
            if (stopping || !serverReady || pollRemaining <= 0) return;
            if (!RewardFrameBudget.TryTake(Time.frameCount)) { SchedulePoll(); return; }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                for (int scanned = 0; scanned < 32 && pollRemaining > 0 && pollOwners.First != null && (scanned == 0 || clock.Elapsed.TotalMilliseconds < 2d); scanned++)
                {
                    var node = pollOwners.First; pollOwners.RemoveFirst(); pollOwners.AddLast(node); pollRemaining--;
                    ulong owner = node.Value;
                    if (!live.TryGetValue(owner, out var mini) || mini == null || mini.IsDestroyed) { UntrackMini(owner); emptySince.Remove(owner); continue; }
                    if (mini.AnyMounted()) { emptySince.Remove(owner); continue; }
                    if (!emptySince.TryGetValue(owner, out float since)) { emptySince[owner] = Time.realtimeSinceStartup; continue; }
                    if (Time.realtimeSinceStartup - since < StowSecondsFor(owner)) continue;
                    if (!data.Players.TryGetValue(owner, out var state)) continue;
                    Capture(mini, state); state.InWorld = false;
                    // Persist identity/contents before removing the world copy; one aircraft per shared frame.
                    if (!SaveDataNow(owner)) { state.InWorld = true; break; }
                    UntrackMini(owner); emptySince.Remove(owner); KillIntentionally(mini); break;
                }
            }
            catch (Exception ex) { pollRemaining = 0; PrintError("Aircraft polling stopped for this cycle: " + ex); }
            finally { if (pollOwners.Count == 0) pollRemaining = 0; SchedulePoll(); }
        }

        // The fuel tank is a child StorageContainer. Its own OwnerID is not a
        // reliable indication of who owns the aircraft, so use the exact fuel
        // container and the personal aircraft's persisted network identity.
        private Minicopter ManagedFuelAircraft(StorageContainer container)
        {
            if (container == null || container.IsDestroyed || data == null) return null;
            BaseEntity parent = container.GetParentEntity();
            while (parent != null && !(parent is Minicopter)) parent = parent.GetParentEntity();
            var mini = parent as Minicopter;
            if (mini == null || mini.IsDestroyed || mini.net == null || mini.OwnerID == 0) return null;
            var fuel = mini.GetFuelSystem() as EntityFuelSystem;
            if (fuel == null || !ReferenceEquals(fuel.GetFuelContainer(), container)) return null;
            MiniState state;
            if (!data.Players.TryGetValue(mini.OwnerID, out state) || state == null) return null;
            Minicopter tracked;
            if (live.TryGetValue(mini.OwnerID, out tracked) && ReferenceEquals(tracked, mini)) return mini;
            return state.InWorld && state.LastEntityId == mini.net.ID.Value ? mini : null;
        }

        private object CanLootEntity(BasePlayer player, StorageContainer container)
        {
            var mini = ManagedFuelAircraft(container);
            return mini != null && (player == null || player.userID != mini.OwnerID) ? (object)false : null;
        }

        // Also reject moves from an already-open fuel panel during a hot reload.
        private object CanMoveItem(Item item, PlayerInventory inventory, ItemContainerId target, int slot, int amount)
        {
            var mini = ManagedFuelAircraft(item?.parent?.entityOwner as StorageContainer);
            if (mini == null) return null;
            var player = inventory?.GetBaseEntity() as BasePlayer;
            return player == null || player.userID != mini.OwnerID ? (object)false : null;
        }

        private void OnEntityKill(PlayerHelicopter heli)
        {
            var mini = heli as Minicopter;
            if (mini == null || mini.net == null || data == null) return;
            ulong id = mini.net.ID.Value;
            if (intentionalKills.Remove(id)) return;
            Minicopter active;
            if (!live.TryGetValue(mini.OwnerID, out active) || active != mini) return;
            UntrackMini(mini.OwnerID);
            emptySince.Remove(mini.OwnerID);
            MiniState state;
            if (!data.Players.TryGetValue(mini.OwnerID, out state)) return;
            // A destroyed aircraft loses its inventory; the once-per-wipe gift stays spent.
            state.Containers.Clear();
            state.InWorld = false;
            state.LastEntityId = 0;
            state.Health = 0f;
            SaveDataNow(mini.OwnerID);
        }

        private static void GetPlacement(BasePlayer player, out Vector3 position, out Quaternion rotation)
        {
            Vector3 forward = player.eyes.BodyForward();
            forward.y = 0;
            if (forward.sqrMagnitude < 0.01f) forward = player.transform.forward;
            position = player.transform.position + forward.normalized * 3f + Vector3.up;
            rotation = Quaternion.Euler(0, player.eyes.rotation.eulerAngles.y - 90f, 0);
        }

        // Re-read the prefab baseline on every load. Reapplying after a hot reload
        // must not compound an already-tuned world's thrust value.
        private void ApplyFlightTuning(Minicopter mini)
        {
            try
            {
                if (mini == null || mini.IsDestroyed || ThrustField == null || ControllerField == null || StartupField == null)
                    throw new InvalidOperationException("Minicopter flight fields unavailable.");
                if (vanillaThrust <= 0f)
                {
                    var prefab = GameManager.server.FindPrefab(Prefab)?.GetComponent<Minicopter>();
                    if (prefab == null) throw new InvalidOperationException("Minicopter prefab unavailable.");
                    float baseline = (float)ThrustField.GetValue(prefab);
                    if (baseline <= 0f || float.IsNaN(baseline) || float.IsInfinity(baseline))
                        throw new InvalidOperationException("Minicopter prefab thrust invalid.");
                    vanillaThrust = baseline;
                }
                var controller = ControllerField.GetValue(mini) as VehicleEngineController<PlayerHelicopter>;
                if (controller == null) throw new InvalidOperationException("Minicopter engine unavailable.");
                float oldThrust = (float)ThrustField.GetValue(mini);
                float oldStartup = (float)StartupField.GetValue(controller);
                try
                {
                    StartupField.SetValue(controller, settings.EngineStartupSeconds);
                    ThrustField.SetValue(mini, vanillaThrust * settings.ThrustMultiplier);
                    if (Math.Abs((float)ThrustField.GetValue(mini) - vanillaThrust * settings.ThrustMultiplier) > 0.01f ||
                        Math.Abs((float)StartupField.GetValue(controller) - settings.EngineStartupSeconds) > 0.01f)
                        throw new InvalidOperationException("Minicopter flight tuning did not stick.");
                }
                catch
                {
                    ThrustField.SetValue(mini, oldThrust);
                    StartupField.SetValue(controller, oldStartup);
                    throw;
                }
            }
            catch (Exception e)
            {
                if (flightTuningWarningLogged) return;
                flightTuningWarningLogged = true;
                PrintWarning("Personal minicopter flight tuning unavailable; aircraft keeps its previous flight settings: " + e.Message);
            }
        }

        private static void MountDriver(BasePlayer player, Minicopter mini)
        {
            foreach (var point in mini.mountPoints)
            {
                if (!point.isDriver || point.mountable == null) continue;
                point.mountable.AttemptMount(player, doMountChecks: false);
                return;
            }
        }

        private static bool GrantFuel(StorageContainer tank, int amount)
        {
            if (amount <= 0) return true;
            if (tank.allowedItem == null) return false;
            int stackSize = Mathf.Max(1, tank.allowedItem.stackable);
            while (amount > 0)
            {
                int batch = Math.Min(amount, stackSize);
                var item = ItemManager.CreateByItemID(tank.allowedItem.itemid, batch);
                if (item == null) return false;
                if (!item.MoveToContainer(tank.inventory))
                {
                    item.Remove();
                    return false;
                }
                amount -= batch;
            }
            return true;
        }

        private static List<StorageContainer> GetContainers(Minicopter mini)
        {
            var containers = new List<StorageContainer>();
            var fuel = mini.GetFuelSystem() as EntityFuelSystem;
            var tank = fuel == null ? null : fuel.GetFuelContainer();
            if (tank != null) containers.Add(tank);
            AddChildContainers(mini, tank, containers);
            return containers;
        }

        private static void AddChildContainers(BaseEntity parent, StorageContainer tank, List<StorageContainer> containers)
        {
            foreach (var child in parent.children)
            {
                var storage = child as StorageContainer;
                if (storage != null && storage != tank && !containers.Contains(storage)) containers.Add(storage);
                AddChildContainers(child, tank, containers);
            }
        }

        private static string ContainerKey(StorageContainer container, StorageContainer fuel, Dictionary<string, int> counts)
        {
            if (container == fuel) return "fuel";
            string name = container.ShortPrefabName ?? "storage";
            int count;
            counts.TryGetValue(name, out count);
            counts[name] = count + 1;
            return name + ":" + count;
        }

        private static void Capture(Minicopter mini, MiniState state)
        {
            state.Skin = mini.skinID;
            state.Health = mini.Health();
            state.Containers = new List<ContainerState>();
            var fuel = mini.GetFuelSystem() as EntityFuelSystem;
            var tank = fuel == null ? null : fuel.GetFuelContainer();
            var counts = new Dictionary<string, int>();
            foreach (var storage in GetContainers(mini))
            {
                if (storage.inventory == null) continue;
                var saved = new ContainerState { Key = ContainerKey(storage, tank, counts) };
                foreach (var item in storage.inventory.itemList) saved.Items.Add(CaptureItem(item));
                if (saved.Items.Count > 0) state.Containers.Add(saved);
            }
        }

        private static ItemState CaptureItem(Item item)
        {
            var saved = new ItemState
            {
                Id = item.info.itemid, Amount = item.amount, Position = item.position,
                Skin = item.skin, Condition = item.condition, MaxCondition = item.maxCondition,
                Fuel = item.fuel, BlueprintTarget = item.blueprintTarget,
                Name = item.name, Text = item.text, Flags = (int)item.flags,
                DataInt = item.instanceData?.dataInt ?? 0,
                DataFloat = item.instanceData?.dataFloat ?? 0f
            };
            if (item.contents != null)
            {
                saved.Contents = new List<ItemState>();
                foreach (var child in item.contents.itemList) saved.Contents.Add(CaptureItem(child));
            }
            return saved;
        }

        private static bool Restore(Minicopter mini, MiniState state)
        {
            mini.skinID = state.Skin;
            if (state.Health > 0f) mini.SetHealth(state.Health);
            var fuel = mini.GetFuelSystem() as EntityFuelSystem;
            var tank = fuel == null ? null : fuel.GetFuelContainer();
            var counts = new Dictionary<string, int>();
            var targets = new Dictionary<string, StorageContainer>();
            foreach (var storage in GetContainers(mini))
                targets[ContainerKey(storage, tank, counts)] = storage;

            foreach (var saved in state.Containers ?? new List<ContainerState>())
            {
                StorageContainer storage;
                if (!targets.TryGetValue(saved.Key, out storage) || storage.inventory == null) return false;
                foreach (var itemData in saved.Items ?? new List<ItemState>())
                {
                    var item = RestoreItem(itemData);
                    if (item == null || !item.MoveToContainer(storage.inventory, itemData.Position))
                    {
                        item?.Remove();
                        return false;
                    }
                }
            }
            mini.SendNetworkUpdateImmediate();
            return true;
        }

        private static Item RestoreItem(ItemState saved)
        {
            var item = ItemManager.CreateByItemID(saved.Id, saved.Amount, saved.Skin);
            if (item == null) return null;
            item.condition = saved.Condition;
            item.maxCondition = saved.MaxCondition;
            item.fuel = saved.Fuel;
            item.blueprintTarget = saved.BlueprintTarget;
            item.name = saved.Name;
            item.text = saved.Text;
            item.flags = (Item.Flag)saved.Flags;
            if (saved.DataInt != 0 || saved.DataFloat != 0f)
                item.instanceData = new ProtoBuf.Item.InstanceData { ShouldPool = false, dataInt = saved.DataInt, dataFloat = saved.DataFloat };
            if (saved.Contents != null && saved.Contents.Count > 0)
            {
                int capacity = saved.Contents.Count;
                foreach (var childData in saved.Contents) capacity = Math.Max(capacity, childData.Position + 1);
                if (item.contents == null)
                {
                    item.contents = new ItemContainer();
                    item.contents.ServerInitialize(item, capacity);
                    item.contents.GiveUID();
                }
                else item.contents.capacity = Math.Max(item.contents.capacity, capacity);
                foreach (var childData in saved.Contents)
                {
                    var child = RestoreItem(childData);
                    if (child == null || !child.MoveToContainer(item.contents, childData.Position))
                    {
                        child?.Remove();
                        item.Remove();
                        return null;
                    }
                }
            }
            return item;
        }

        private void WriteMiniSnapshot(long sequence)
        {
            data.Sequence = sequence;
            string temporary = dataPath + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(dataPath));
            byte[] bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(data, Formatting.Indented));
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
            if (File.Exists(dataPath)) File.Replace(temporary, dataPath, dataPath + ".bak"); else File.Move(temporary, dataPath);
        }
        private bool SaveDataNow(ulong owner = 0, bool force = false)
        {
            if (storageFailed || stateJournal == null || data == null) return false;
            try
            {
                if (owner == 0) stateJournal.Checkpoint(WriteMiniSnapshot, force);
                else stateJournal.Append(new Dictionary<string, object>
                {
                    ["p:" + owner] = data.Players.TryGetValue(owner, out var state) ? state : null,
                    ["s:" + owner] = data.StowPreferences.TryGetValue(owner, out int seconds) ? (object)seconds : null
                });
                return true;
            }
            catch (Exception e) { storageFailed = true; serverReady = false; PrintError("Aircraft data save failed: " + e); return false; }
        }

        private void KillIntentionally(Minicopter mini)
        {
            if (mini == null || mini.IsDestroyed) return;
            if (mini.net != null) intentionalKills.Add(mini.net.ID.Value);
            // Suppress ordinary loot drops from a stow or failed restoration. The saved
            // snapshot remains the only source of these items after the entity is removed.
            foreach (var storage in GetContainers(mini))
            {
                if (storage.inventory == null) continue;
                foreach (var item in new List<Item>(storage.inventory.itemList)) item.Remove();
            }
            mini.Kill();
        }

        private void Say(BasePlayer player, string key) => SendReply(player, lang.GetMessage(key, this, player.UserIDString));

        private void Say(BasePlayer player, string key, params object[] args) =>
            SendReply(player, string.Format(CultureInfo.InvariantCulture, lang.GetMessage(key, this, player.UserIDString), args));

        private void RegisterMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["TimeUsage"] = "Use /mini to summon, /mini time to check, /mini time <1-3600 whole seconds> to set, or /mini time reset for the server default.",
                ["StowTime"] = "Your minicopter stows {0} seconds after the last rider exits; boarding cancels the countdown. Change with /mini time <seconds> (1-3600).",
                ["TimeSaved"] = "Saved: stow after {0} seconds without riders. An empty aircraft starts a fresh countdown now. Use /mini time reset for the server default.",
                ["TimeSaveFailed"] = "Could not save the delay. Your previous setting and countdown were kept; please try again later.",
                ["Unavailable"] = "Your minicopter is temporarily unavailable. Please contact an admin.",
                ["RestoreFailed"] = "Your stored minicopter could not be restored safely. Its contents were kept; please contact an admin.",
                ["FuelFailed"] = "Could not fill the minicopter fuel tank; summon cancelled.",
                ["Ready"] = "Your minicopter is ready. You can recall it with /mini at any time; riders left behind may fall.",
                ["Recalled"] = "Your minicopter has returned. Riders were dismounted at its previous location."
            }, this, "en");
            var chinese = new Dictionary<string, string>
            {
                ["TimeUsage"] = "召唤：/mini；查询收起时间：/mini time；设置：/mini time 秒数（1～3600 的整数）；恢复服务器默认：/mini time reset。",
                ["StowTime"] = "本机最后一人下机 {0} 秒后自动收起，重新上机取消计时。可用 /mini time 秒数 修改（1～3600）。",
                ["TimeSaved"] = "已保存：最后一人下机 {0} 秒后收起；若当前飞机无人乘坐，从现在重新计时。用 /mini time reset 恢复服务器默认。",
                ["TimeSaveFailed"] = "收起时间保存失败，原设置及计时未变，请稍后重试。",
                ["Unavailable"] = "随身飞机暂不可用，请联系管理员。",
                ["RestoreFailed"] = "飞机状态无法安全恢复，已保留存储数据，请联系管理员。",
                ["FuelFailed"] = "无法向飞机油箱加入燃料，已取消召唤。",
                ["Ready"] = "小飞机已就位。别人也能驾驶，但你随时可用 /mini 取回；机上人员可能从高空坠落。",
                ["Recalled"] = "小飞机已取回；原机上人员已在原处离座。"
            };
            lang.RegisterMessages(chinese, this, "zh");
            lang.RegisterMessages(chinese, this, "zh-CN");
        }
// BEGIN SHARED REWARD FRAME BUDGET (generated; edit src/shared/RewardFrameBudget.cs)
// Main-thread-only slot shared by independently compiled challenge plugins.
// Only primitive data is shared, so plugin reloads cannot retain old game/plugin objects.
private static class RewardFrameBudget
{
    private const int Ordinary = 0, HeliReward = 1, LastGranted = 2;
    private const uint WaitLeaseFrames = 8;
    private static int[] slot;
    private static long[] turns;

    public static bool TryTake(int frame) => TryTake(frame, Ordinary);
    public static bool TryTakeHeliReward(int frame) => TryTake(frame, HeliReward);

    public static void CancelHeliRewardWait()
    {
        if (turns != null) turns[HeliReward] = -1;
    }

    private static bool TryTake(int frame, int lane)
    {
        if (slot == null)
        {
            // Keep the original slot during rolling upgrades so old consumers
            // still share the same one-grant-per-frame ceiling.
            const string key = "owalabuy.rustserver.reward-frame-budget.v1";
            slot = System.AppDomain.CurrentDomain.GetData(key) as int[];
            if (slot == null || slot.Length != 1)
            {
                slot = new[] { int.MinValue };
                System.AppDomain.CurrentDomain.SetData(key, slot);
            }
        }
        if (turns == null)
        {
            const string key = "owalabuy.rustserver.reward-frame-turns.v1";
            turns = System.AppDomain.CurrentDomain.GetData(key) as long[];
            if (turns == null)
            {
                turns = new long[] { -1, -1, -1 };
                System.AppDomain.CurrentDomain.SetData(key, turns);
            }
        }
        long otherWait = turns[1 - lane];
        bool otherWaiting = otherWait >= 0 && unchecked((uint)(frame - (int)otherWait)) <= WaitLeaseFrames;
        // A denied group gets the next turn after the previous winner. A short
        // lease releases the turn if its queue stops calling back.
        if (slot[0] == frame || (turns[LastGranted] == lane && otherWaiting))
        {
            turns[lane] = unchecked((uint)frame);
            return false;
        }
        slot[0] = frame;
        turns[LastGranted] = lane;
        turns[lane] = -1;
        return true;
    }
}
// END SHARED REWARD FRAME BUDGET
// BEGIN LOCAL RECORD JOURNAL (generated; edit src/shared/RecordJournal.cs)
// Independently implemented local record journal. Embedded by tools/sync-record-journal.py.
// Only plain record values cross this boundary; no game objects or background threads.
private sealed class RecordJournal
{
    private const int MaximumRecordBytes = 1024 * 1024;
    private const long MaximumJournalBytes = 64L * 1024 * 1024;
    private readonly string path, scope;
    private bool dirty, faulted, incompleteTail;
    public long Sequence { get; private set; }
    public long Bytes { get; private set; }
    private sealed class Frame
    {
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public int Version = 1;
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public string Scope;
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public long Sequence;
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JToken> Values;
    }
    // Keep encoded decimal digits without sacrificing very small/large game floats.
    // The default JToken reader also interprets ISO-looking player/item names as dates.
    private sealed class RecordReader : Newtonsoft.Json.JsonTextReader
    {
        private readonly string json;
        private int line = 1, lineStart;
        public RecordReader(string value) : base(new System.IO.StringReader(value))
        { json = value; DateParseHandling = Newtonsoft.Json.DateParseHandling.None; CloseInput = true; }
        private static bool NumberCharacter(char value)
        { return value >= '0' && value <= '9' || value == '+' || value == '-' || value == '.' || value == 'e' || value == 'E'; }
        public override bool Read()
        {
            bool result = base.Read();
            if (!result || TokenType != Newtonsoft.Json.JsonToken.Float || !(Value is double)) return result;
            while (line < LineNumber && lineStart < json.Length)
            {
                while (lineStart < json.Length && json[lineStart] != '\r' && json[lineStart] != '\n') lineStart++;
                if (lineStart < json.Length && json[lineStart++] == '\r' && lineStart < json.Length && json[lineStart] == '\n') lineStart++;
                line++;
            }
            int end = lineStart + LinePosition, start = end;
            if (end > json.Length) return result;
            while (start > lineStart && NumberCharacter(json[start - 1])) start--;
            if (start < end && decimal.TryParse(json.Substring(start, end - start), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out decimal exact) && exact != 0 && (double)exact == (double)Value)
                SetToken(Newtonsoft.Json.JsonToken.Float, exact, false);
            return result;
        }
    }
    public RecordJournal(string file, string identity, long checkpoint, System.Action<string, Newtonsoft.Json.Linq.JToken> apply)
    {
        if (string.IsNullOrEmpty(identity) || checkpoint < 0) throw new System.IO.InvalidDataException("Invalid journal identity/checkpoint.");
        path = file; scope = identity; Sequence = checkpoint;
        if (!System.IO.File.Exists(path)) return;
        using (var stream = System.IO.File.OpenRead(path))
        using (var reader = new System.IO.BinaryReader(stream))
        using (var hash = System.Security.Cryptography.SHA256.Create())
        {
            Bytes = stream.Length;
            if (Bytes > MaximumJournalBytes) throw new System.IO.InvalidDataException("Journal size limit exceeded.");
            dirty = Bytes > 0;
            while (stream.Position < stream.Length)
            {
                // Only an incomplete last frame may be a torn append. Complete corruption fails closed.
                if (stream.Length - stream.Position < 8) { incompleteTail = true; break; }
                int length = reader.ReadInt32(), complement = reader.ReadInt32();
                if (length < 1 || length > MaximumRecordBytes || complement != ~length) throw new System.IO.InvalidDataException("Invalid journal length.");
                if (stream.Length - stream.Position < length + 32) { incompleteTail = true; break; }
                byte[] payload = reader.ReadBytes(length), checksum = reader.ReadBytes(32), actual = hash.ComputeHash(payload);
                for (int i = 0; i < actual.Length; i++) if (actual[i] != checksum[i]) throw new System.IO.InvalidDataException("Journal checksum mismatch.");
                Frame frame;
                using (var json = new RecordReader(System.Text.Encoding.UTF8.GetString(payload)))
                    frame = Newtonsoft.Json.JsonSerializer.Create(new Newtonsoft.Json.JsonSerializerSettings
                    { DateParseHandling = Newtonsoft.Json.DateParseHandling.None, CheckAdditionalContent = true }).Deserialize<Frame>(json);
                if (frame == null || frame.Version != 1 || string.IsNullOrEmpty(frame.Scope) || frame.Sequence < 1 ||
                    frame.Values == null || frame.Values.Count < 1 || frame.Values.Count > 4096) throw new System.IO.InvalidDataException("Invalid journal frame.");
                foreach (var entry in frame.Values) if (string.IsNullOrEmpty(entry.Key)) throw new System.IO.InvalidDataException("Invalid journal key.");
                if (frame.Scope != scope || frame.Sequence <= checkpoint) continue;
                if (Sequence == long.MaxValue || frame.Sequence != Sequence + 1) throw new System.IO.InvalidDataException("Journal sequence gap.");
                foreach (var entry in frame.Values) apply(entry.Key, entry.Value);
                Sequence = frame.Sequence;
            }
        }
    }
    public void Append(string key, object value)
    { Append(new System.Collections.Generic.Dictionary<string, object> { [key] = value }); }
    public void Append(System.Collections.Generic.Dictionary<string, object> values)
    {
        if (faulted) throw new System.IO.IOException("Journal failed; reload required.");
        if (incompleteTail) throw new System.IO.IOException("Checkpoint incomplete journal tail before appending.");
        try
        {
            if (values == null || values.Count < 1 || values.Count > 4096) throw new System.IO.InvalidDataException("Invalid journal batch.");
            var frame = new Frame { Scope = scope, Sequence = checked(Sequence + 1), Values = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JToken>() };
            foreach (var entry in values)
            {
                if (string.IsNullOrEmpty(entry.Key)) throw new System.IO.InvalidDataException("Empty journal key.");
                frame.Values.Add(entry.Key, entry.Value == null ? Newtonsoft.Json.Linq.JValue.CreateNull() : Newtonsoft.Json.Linq.JToken.FromObject(entry.Value));
            }
            byte[] payload = System.Text.Encoding.UTF8.GetBytes(Newtonsoft.Json.JsonConvert.SerializeObject(frame, Newtonsoft.Json.Formatting.None));
            if (payload.Length > MaximumRecordBytes || Bytes + payload.Length + 40 > MaximumJournalBytes) throw new System.IO.InvalidDataException("Journal capacity exceeded; checkpoint required.");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            using (var stream = new System.IO.FileStream(path, System.IO.FileMode.Append, System.IO.FileAccess.Write, System.IO.FileShare.Read))
            using (var writer = new System.IO.BinaryWriter(stream))
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                writer.Write(payload.Length); writer.Write(~payload.Length); writer.Write(payload); writer.Write(hash.ComputeHash(payload));
                writer.Flush(); stream.Flush(true);
            }
            Bytes += payload.Length + 40; Sequence = frame.Sequence; dirty = true;
        }
        catch { faulted = true; throw; }
    }
    public void Checkpoint(System.Action<long> writeSnapshot, bool force = false)
    {
        if (faulted) throw new System.IO.IOException("Journal failed; uncertain writes cannot be checkpointed.");
        if (!dirty && !force) return;
        try
        {
            // Snapshot atomically commits Sequence before truncation. Retained old frames cannot regress it.
            writeSnapshot(Sequence);
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            using (var stream = new System.IO.FileStream(path, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.Read)) stream.Flush(true);
            Bytes = 0; dirty = false; incompleteTail = false;
        }
        catch { faulted = true; throw; }
    }
}
// END LOCAL RECORD JOURNAL
    }
}
