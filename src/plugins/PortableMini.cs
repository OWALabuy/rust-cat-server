// The original spawn placement offset was adapted from Spawn Heli 3.2.2
// by SpooksAU (Apache-2.0). See PortableMini.NOTICE.md.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Portable Mini", "OWALabuy", "1.0.0")]
    [Description("Personal minicopters with owner recall and persistent stowed contents.")]
    public class PortableMini : RustPlugin
    {
        private const string Prefab = "assets/content/vehicles/minicopter/minicopter.entity.prefab";
        private const float PollSeconds = 1f;
        private const float AutoSaveSeconds = 60f;

        private const BindingFlags AllInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static readonly FieldInfo ThrustField =
            typeof(BaseHelicopter).GetField("engineThrustMax", AllInstance);
        private static readonly FieldInfo ControllerField =
            typeof(PlayerHelicopter).GetField("engineController", AllInstance);
        private static readonly FieldInfo StartupField =
            typeof(VehicleEngineController<PlayerHelicopter>).GetField("engineStartupTime", AllInstance);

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
            public string WipeId = string.Empty;
            public Dictionary<ulong, int> StowPreferences = new Dictionary<ulong, int>();
            public Dictionary<ulong, MiniState> Players = new Dictionary<ulong, MiniState>();
        }

        private Settings settings;
        private SaveData data;
        private bool dataDirty;
        private bool serverReady;
        private bool flightTuningWarningLogged;
        private float vanillaThrust;

        private readonly Dictionary<ulong, Minicopter> live = new Dictionary<ulong, Minicopter>();
        private readonly Dictionary<ulong, ulong> fuelTankOwners = new Dictionary<ulong, ulong>();
        private readonly Dictionary<ulong, float> emptySince = new Dictionary<ulong, float>();
        private readonly HashSet<ulong> intentionalKills = new HashSet<ulong>();
        private readonly HashSet<ulong> ambiguousOwners = new HashSet<ulong>();
        private readonly List<ulong> ownerBuffer = new List<ulong>();

        private Timer pollTimer;
        private Timer saveTimer;

        #region Config & Lang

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
                if (settings.FirstSummonFuel < 0 ||
                    !ValidStowSeconds(settings.StowSeconds) ||
                    float.IsNaN(settings.ThrustMultiplier) || float.IsInfinity(settings.ThrustMultiplier) ||
                    settings.ThrustMultiplier < 1f || settings.ThrustMultiplier > 1.5f ||
                    float.IsNaN(settings.EngineStartupSeconds) || float.IsInfinity(settings.EngineStartupSeconds) ||
                    settings.EngineStartupSeconds < 0.5f || settings.EngineStartupSeconds > 5f)
                {
                    throw new InvalidOperationException(
                        "Fuel must be nonnegative, stow delay 1-3600 seconds, thrust multiplier 1.0-1.5 and engine startup 0.5-5 seconds.");
                }
            }
            catch (Exception ex)
            {
                PrintError("Invalid PortableMini config: " + ex.Message);
                settings = new Settings { Enabled = false };
            }
        }

        protected override void SaveConfig() => Config.WriteObject(settings, true);

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["TimeUsage"] = "Usage: /mini (summon/recall), /mini time [1-3600|reset].",
                ["StowTime"] = "Auto-stows {0}s after everyone exits. Change with /mini time <1-3600>.",
                ["TimeSaved"] = "Saved: auto-stows after {0}s empty (/mini time reset for default).",
                ["TimeSaveFailed"] = "Failed to save timer. Previous setting kept; try again.",
                ["Unavailable"] = "Minicopter service unavailable. Contact staff.",
                ["RestoreFailed"] = "Couldn't safely restore your mini (contents kept). Contact staff.",
                ["FuelFailed"] = "Fuel tank fill failed. Summon cancelled.",
                ["Ready"] = "Minicopter ready. Recall anytime with /mini (passenger landing form not guaranteed).",
                ["Recalled"] = "Minicopter recalled. Former passengers have entered immediate free fall."
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["TimeUsage"] = "用法：/mini 唤出或召回；/mini time [1-3600|reset] 调自动收回时长。",
                ["StowTime"] = "全员离座 {0} 秒后自动收回；用 /mini time <1-3600> 修改。",
                ["TimeSaved"] = "已改为离座 {0} 秒后自动收回（/mini time reset 恢复默认）。",
                ["TimeSaveFailed"] = "保存失败，沿用原时长，稍后再试。",
                ["Unavailable"] = "随身飞机暂不可用，请联系管理员。",
                ["RestoreFailed"] = "飞机恢复异常（机内物品已保住），请联系管理员。",
                ["FuelFailed"] = "加注燃油失败，已取消召唤。",
                ["Ready"] = "小飞机已停好，随时 /mini 召回（空中召回不保乘客落地姿势）。",
                ["Recalled"] = "飞机已收回。原机乘客已就地自由落体。"
            };
            lang.RegisterMessages(zh, this, "zh");
            lang.RegisterMessages(zh, this, "zh-CN");

            var ru = new Dictionary<string, string>
            {
                ["TimeUsage"] = "/mini — вызвать или убрать миникоптер. /mini time [1-3600|reset] — задать задержку в секундах или сбросить её.",
                ["StowTime"] = "Миникоптер убирается через {0} с после высадки последнего пассажира или пилота. Изменить: /mini time <1-3600>.",
                ["TimeSaved"] = "Пустой миникоптер будет убран через {0} с. Вернуть исходную задержку: /mini time reset.",
                ["TimeSaveFailed"] = "Не удалось сохранить таймер. Действует прежняя задержка. Попробуйте позже.",
                ["Unavailable"] = "Миникоптер временно недоступен. Обратитесь к администратору.",
                ["RestoreFailed"] = "Не удалось безопасно восстановить миникоптер (вещи сохранены). Обратитесь к администрации.",
                ["FuelFailed"] = "Не удалось заправить бак. Вызов отменён.",
                ["Ready"] = "Миникоптер припаркован. Убрать — /mini. При отзыве в воздухе мягкая посадка пассажирам не гарантируется.",
                ["Recalled"] = "Миникоптер убран. Бывшие пассажиры отправлены в свободное падение."
            };
            lang.RegisterMessages(ru, this, "ru");
        }

        #endregion

        #region Lifecycle & Persistence

        private void Init()
        {
            LoadData();
        }

        private void OnServerInitialized()
        {
            if (data == null)
            {
                return;
            }

            if (data.WipeId != SaveRestore.WipeId)
            {
                ResetForWipe();
            }

            ReconcileWorldAircraft();
            serverReady = true;
            pollTimer = timer.Every(PollSeconds, PollAircraft);
            saveTimer = timer.Every(AutoSaveSeconds, FlushIfDirty);
        }

        private void OnNewSave(string filename)
        {
            if (data == null)
            {
                return;
            }

            ClearTracking();
            ResetForWipe();
        }

        private void OnServerSave()
        {
            CaptureLiveAircraft();
            FlushIfDirty();
        }

        private void Unload()
        {
            serverReady = false;
            pollTimer?.Destroy();
            pollTimer = null;
            saveTimer?.Destroy();
            saveTimer = null;

            // Leave active aircraft in the world on plugin reload; snapshot their contents first.
            CaptureLiveAircraft();
            FlushIfDirty();
            ClearTracking();
        }

        private void LoadData()
        {
            try
            {
                if (!Interface.Oxide.DataFileSystem.ExistsDatafile(Name))
                {
                    data = new SaveData();
                    return;
                }

                data = Interface.Oxide.DataFileSystem.ReadObject<SaveData>(Name);
                if (data == null || data.Players == null || data.StowPreferences == null)
                {
                    throw new InvalidOperationException("Invalid aircraft data structure.");
                }

                foreach (var pair in data.Players)
                {
                    if (pair.Key == 0 || pair.Value == null)
                    {
                        throw new InvalidOperationException("Invalid aircraft player entry.");
                    }

                    if (pair.Value.Containers == null)
                    {
                        pair.Value.Containers = new List<ContainerState>();
                    }
                }

                var badPrefs = new List<ulong>();
                foreach (var pair in data.StowPreferences)
                {
                    if (pair.Key == 0 || !ValidStowSeconds(pair.Value))
                    {
                        badPrefs.Add(pair.Key);
                    }
                }
                foreach (ulong key in badPrefs)
                {
                    data.StowPreferences.Remove(key);
                    dataDirty = true;
                }
            }
            catch (Exception ex)
            {
                data = null;
                PrintError("Unable to read aircraft data; /mini disabled to prevent item loss: " + ex.Message);
            }
        }

        private void ResetForWipe()
        {
            data.WipeId = SaveRestore.WipeId ?? string.Empty;
            data.Players.Clear();
            ambiguousOwners.Clear();
            dataDirty = true;
            SaveDataNow();
        }

        private bool SaveDataNow()
        {
            if (data == null)
            {
                return false;
            }

            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(Name, data);
                dataDirty = false;
                return true;
            }
            catch (Exception ex)
            {
                PrintError("Aircraft data save failed: " + ex.Message);
                return false;
            }
        }

        private void FlushIfDirty()
        {
            if (dataDirty)
            {
                SaveDataNow();
            }
        }

        private void ReconcileWorldAircraft()
        {
            var candidates = new Dictionary<ulong, List<Minicopter>>();
            foreach (BaseNetworkable networkable in BaseNetworkable.serverEntities)
            {
                var mini = networkable as Minicopter;
                if (mini == null || mini.IsDestroyed || mini.OwnerID == 0)
                {
                    continue;
                }

                MiniState state;
                if (!data.Players.TryGetValue(mini.OwnerID, out state) || state.LastEntityId == 0)
                {
                    continue;
                }

                List<Minicopter> list;
                if (!candidates.TryGetValue(mini.OwnerID, out list))
                {
                    list = new List<Minicopter>();
                    candidates[mini.OwnerID] = list;
                }
                list.Add(mini);
            }

            foreach (var pair in candidates)
            {
                MiniState state = data.Players[pair.Key];
                Minicopter match = null;
                for (int i = 0; i < pair.Value.Count; i++)
                {
                    Minicopter candidate = pair.Value[i];
                    if (candidate.net != null && candidate.net.ID.Value == state.LastEntityId)
                    {
                        match = candidate;
                        break;
                    }
                }

                if (match == null && state.InWorld && pair.Value.Count == 1)
                {
                    match = pair.Value[0];
                }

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
                if (match.net != null && state.LastEntityId != match.net.ID.Value)
                {
                    state.LastEntityId = match.net.ID.Value;
                    dataDirty = true;
                }
            }

            FlushIfDirty();
        }

        private void CaptureLiveAircraft()
        {
            if (data == null || live.Count == 0)
            {
                return;
            }

            foreach (var pair in live)
            {
                Minicopter mini = pair.Value;
                if (mini == null || mini.IsDestroyed)
                {
                    continue;
                }

                MiniState state;
                if (!data.Players.TryGetValue(pair.Key, out state))
                {
                    continue;
                }

                Capture(mini, state);
                dataDirty = true;
            }
        }

        private void TrackMini(ulong owner, Minicopter mini)
        {
            UntrackMini(owner);
            live[owner] = mini;

            StorageContainer tank = GetFuelTank(mini);
            if (tank != null && tank.net != null)
            {
                fuelTankOwners[tank.net.ID.Value] = owner;
            }
        }

        private void UntrackMini(ulong owner)
        {
            Minicopter existing;
            if (live.TryGetValue(owner, out existing))
            {
                live.Remove(owner);
                if (existing != null)
                {
                    StorageContainer tank = GetFuelTank(existing);
                    if (tank != null && tank.net != null)
                    {
                        fuelTankOwners.Remove(tank.net.ID.Value);
                    }
                }
            }
            emptySince.Remove(owner);
        }

        private void ClearTracking()
        {
            live.Clear();
            fuelTankOwners.Clear();
            emptySince.Clear();
            intentionalKills.Clear();
            ambiguousOwners.Clear();
        }

        #endregion

        #region Commands & Menu API

        [ChatCommand("mini")]
        private void MiniCommand(BasePlayer player, string command, string[] args)
        {
            if (player == null || !player.IsConnected || player.IsNpc)
            {
                return;
            }

            if (!serverReady || data == null || !settings.Enabled)
            {
                Say(player, "Unavailable");
                return;
            }

            if (args != null && args.Length != 0)
            {
                StowTimeCommand(player, args);
                return;
            }

            if (ambiguousOwners.Contains(player.userID))
            {
                Say(player, "Unavailable");
                return;
            }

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

            Summon(player, position, rotation);
        }

        private void Summon(BasePlayer player, Vector3 position, Quaternion rotation)
        {
            MiniState state;
            if (!data.Players.TryGetValue(player.userID, out state))
            {
                state = new MiniState();
                data.Players[player.userID] = state;
            }

            bool previousGift = state.GiftClaimed;
            bool previousInWorld = state.InWorld;
            ulong previousId = state.LastEntityId;
            ulong previousSkin = state.Skin;
            float previousHealth = state.Health;
            List<ContainerState> previousContainers = state.Containers;

            var mini = GameManager.server.CreateEntity(Prefab, position, rotation) as Minicopter;
            if (mini == null)
            {
                Say(player, "Unavailable");
                return;
            }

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
                StorageContainer tank = GetFuelTank(mini);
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
            dataDirty = true;

            if (!SaveDataNow())
            {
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

        private void Recall(BasePlayer owner, Minicopter mini, Vector3 position, Quaternion rotation)
        {
            var riders = new List<BasePlayer>();
            mini.GetMountedPlayers(riders);
            for (int i = 0; i < riders.Count; i++)
            {
                BasePlayer rider = riders[i];
                if (rider == null)
                {
                    continue;
                }

                BaseMountable seat = rider.GetMounted();
                if (seat != null)
                {
                    seat.DismountPlayer(rider, true);
                }
                rider.EnsureDismounted();
            }

            if (owner.isMounted)
            {
                owner.GetMounted()?.DismountPlayer(owner, true);
            }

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
            if (!reset && (!int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out seconds) ||
                           !ValidStowSeconds(seconds)))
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
            if (reset)
            {
                data.StowPreferences.Remove(player.userID);
            }
            else
            {
                data.StowPreferences[player.userID] = seconds;
            }

            dataDirty = true;
            if (!SaveDataNow())
            {
                if (hadPrevious)
                {
                    data.StowPreferences[player.userID] = previous;
                }
                else
                {
                    data.StowPreferences.Remove(player.userID);
                }

                Say(player, "TimeSaveFailed");
                return false;
            }

            Minicopter mini;
            if (live.TryGetValue(player.userID, out mini) && mini != null && !mini.IsDestroyed && !mini.AnyMounted())
            {
                emptySince[player.userID] = Time.realtimeSinceStartup;
            }
            else
            {
                emptySince.Remove(player.userID);
            }

            Say(player, "TimeSaved", StowSecondsFor(player.userID));
            return true;
        }

        [HookMethod("GetServerMenuState")]
        private object GetServerMenuState(BasePlayer player)
        {
            if (player == null || !player.IsConnected || player.IsNpc || !serverReady ||
                data == null || !settings.Enabled || ambiguousOwners.Contains(player.userID))
            {
                return null;
            }

            return new Dictionary<string, object>
            {
                ["Seconds"] = StowSecondsFor(player.userID),
                ["UsesDefault"] = !data.StowPreferences.ContainsKey(player.userID)
            };
        }

        [HookMethod("SetServerMenuStowTime")]
        private bool SetServerMenuStowTime(BasePlayer player, string value)
        {
            if (GetServerMenuState(player) == null)
            {
                return false;
            }

            int seconds = 0;
            bool reset = value == "reset";
            if (!reset && (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) ||
                           !ValidStowSeconds(seconds)))
            {
                return false;
            }

            return SetStowPreference(player, reset, seconds);
        }

        #endregion

        #region Polling & Protection Hooks

        private void PollAircraft()
        {
            if (!serverReady || live.Count == 0)
            {
                return;
            }

            ownerBuffer.Clear();
            foreach (ulong owner in live.Keys)
            {
                ownerBuffer.Add(owner);
            }

            float now = Time.realtimeSinceStartup;
            for (int i = 0; i < ownerBuffer.Count; i++)
            {
                ulong owner = ownerBuffer[i];
                Minicopter mini;
                if (!live.TryGetValue(owner, out mini) || mini == null || mini.IsDestroyed)
                {
                    UntrackMini(owner);
                    continue;
                }

                if (mini.AnyMounted())
                {
                    emptySince.Remove(owner);
                    continue;
                }

                float since;
                if (!emptySince.TryGetValue(owner, out since))
                {
                    emptySince[owner] = now;
                    continue;
                }

                if (now - since < StowSecondsFor(owner))
                {
                    continue;
                }

                MiniState state;
                if (!data.Players.TryGetValue(owner, out state))
                {
                    UntrackMini(owner);
                    continue;
                }

                Capture(mini, state);
                state.InWorld = false;
                dataDirty = true;
                if (!SaveDataNow())
                {
                    state.InWorld = true;
                    continue;
                }

                UntrackMini(owner);
                KillIntentionally(mini);
            }
        }

        private object CanLootEntity(BasePlayer player, StorageContainer container)
        {
            if (fuelTankOwners.Count == 0 || container == null || container.net == null)
            {
                return null;
            }

            ulong owner;
            if (!fuelTankOwners.TryGetValue(container.net.ID.Value, out owner))
            {
                return null;
            }

            return player == null || player.userID != owner ? (object)false : null;
        }

        private object CanMoveItem(Item item, PlayerInventory inventory, ItemContainerId target, int slot, int amount)
        {
            if (fuelTankOwners.Count == 0)
            {
                return null;
            }

            var container = item?.parent?.entityOwner as StorageContainer;
            if (container == null || container.net == null)
            {
                return null;
            }

            ulong owner;
            if (!fuelTankOwners.TryGetValue(container.net.ID.Value, out owner))
            {
                return null;
            }

            var player = inventory?.GetBaseEntity() as BasePlayer;
            return player == null || player.userID != owner ? (object)false : null;
        }

        private void OnEntityKill(PlayerHelicopter heli)
        {
            if (live.Count == 0 && intentionalKills.Count == 0)
            {
                return;
            }

            var mini = heli as Minicopter;
            if (mini == null || mini.net == null || data == null)
            {
                return;
            }

            if (intentionalKills.Remove(mini.net.ID.Value))
            {
                return;
            }

            Minicopter active;
            if (!live.TryGetValue(mini.OwnerID, out active) || active != mini)
            {
                return;
            }

            UntrackMini(mini.OwnerID);
            MiniState state;
            if (!data.Players.TryGetValue(mini.OwnerID, out state))
            {
                return;
            }

            // Destroyed aircraft loses stored inventory; once-per-wipe fuel gift stays spent.
            state.Containers.Clear();
            state.InWorld = false;
            state.LastEntityId = 0;
            state.Health = 0f;
            dataDirty = true;
            SaveDataNow();
        }

        #endregion

        #region Aircraft Helpers

        private static bool ValidStowSeconds(float seconds) =>
            !float.IsNaN(seconds) && !float.IsInfinity(seconds) && seconds >= 1f && seconds <= 3600f;

        private float StowSecondsFor(ulong ownerId)
        {
            int seconds;
            return data.StowPreferences.TryGetValue(ownerId, out seconds) && ValidStowSeconds(seconds)
                ? seconds
                : settings.StowSeconds;
        }

        private static StorageContainer GetFuelTank(Minicopter mini)
        {
            var fuel = mini?.GetFuelSystem() as EntityFuelSystem;
            return fuel == null ? null : fuel.GetFuelContainer();
        }

        private static void GetPlacement(BasePlayer player, out Vector3 position, out Quaternion rotation)
        {
            Vector3 forward = player.eyes.BodyForward();
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.01f)
            {
                forward = player.transform.forward;
            }
            position = player.transform.position + forward.normalized * 3f + Vector3.up;
            rotation = Quaternion.Euler(0f, player.eyes.rotation.eulerAngles.y - 90f, 0f);
        }

        private static void SendNetworkUpdateTree(BaseEntity entity)
        {
            entity.SendNetworkUpdateImmediate();
            if (entity.children == null)
            {
                return;
            }

            for (int i = 0; i < entity.children.Count; i++)
            {
                SendNetworkUpdateTree(entity.children[i]);
            }
        }

        private void ApplyFlightTuning(Minicopter mini)
        {
            try
            {
                if (mini == null || mini.IsDestroyed || ThrustField == null || ControllerField == null || StartupField == null)
                {
                    throw new InvalidOperationException("Minicopter flight fields unavailable.");
                }

                if (vanillaThrust <= 0f)
                {
                    var prefab = GameManager.server.FindPrefab(Prefab)?.GetComponent<Minicopter>();
                    if (prefab == null)
                    {
                        throw new InvalidOperationException("Minicopter prefab unavailable.");
                    }

                    float baseline = (float)ThrustField.GetValue(prefab);
                    if (baseline <= 0f || float.IsNaN(baseline) || float.IsInfinity(baseline))
                    {
                        throw new InvalidOperationException("Minicopter prefab thrust invalid.");
                    }

                    vanillaThrust = baseline;
                }

                var controller = ControllerField.GetValue(mini) as VehicleEngineController<PlayerHelicopter>;
                if (controller == null)
                {
                    throw new InvalidOperationException("Minicopter engine unavailable.");
                }

                StartupField.SetValue(controller, settings.EngineStartupSeconds);
                ThrustField.SetValue(mini, vanillaThrust * settings.ThrustMultiplier);
            }
            catch (Exception ex)
            {
                if (flightTuningWarningLogged)
                {
                    return;
                }

                flightTuningWarningLogged = true;
                PrintWarning("Personal minicopter flight tuning unavailable; aircraft keeps its previous flight settings: " + ex.Message);
            }
        }

        private static void MountDriver(BasePlayer player, Minicopter mini)
        {
            for (int i = 0; i < mini.mountPoints.Count; i++)
            {
                var point = mini.mountPoints[i];
                if (!point.isDriver || point.mountable == null)
                {
                    continue;
                }

                point.mountable.AttemptMount(player, doMountChecks: false);
                return;
            }
        }

        private static bool GrantFuel(StorageContainer tank, int amount)
        {
            if (amount <= 0)
            {
                return true;
            }

            if (tank.allowedItem == null)
            {
                return false;
            }

            int stackSize = Mathf.Max(1, tank.allowedItem.stackable);
            while (amount > 0)
            {
                int batch = Math.Min(amount, stackSize);
                Item item = ItemManager.CreateByItemID(tank.allowedItem.itemid, batch);
                if (item == null)
                {
                    return false;
                }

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
            StorageContainer tank = GetFuelTank(mini);
            if (tank != null)
            {
                containers.Add(tank);
            }
            AddChildContainers(mini, tank, containers);
            return containers;
        }

        private static void AddChildContainers(BaseEntity parent, StorageContainer tank, List<StorageContainer> containers)
        {
            if (parent.children == null)
            {
                return;
            }

            for (int i = 0; i < parent.children.Count; i++)
            {
                BaseEntity child = parent.children[i];
                var storage = child as StorageContainer;
                if (storage != null && storage != tank && !containers.Contains(storage))
                {
                    containers.Add(storage);
                }
                AddChildContainers(child, tank, containers);
            }
        }

        private static string ContainerKey(StorageContainer container, StorageContainer fuel, Dictionary<string, int> counts)
        {
            if (container == fuel)
            {
                return "fuel";
            }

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

            StorageContainer tank = GetFuelTank(mini);
            var counts = new Dictionary<string, int>();
            List<StorageContainer> containers = GetContainers(mini);
            for (int i = 0; i < containers.Count; i++)
            {
                StorageContainer storage = containers[i];
                if (storage.inventory == null)
                {
                    continue;
                }

                var saved = new ContainerState { Key = ContainerKey(storage, tank, counts) };
                for (int j = 0; j < storage.inventory.itemList.Count; j++)
                {
                    saved.Items.Add(CaptureItem(storage.inventory.itemList[j]));
                }

                if (saved.Items.Count > 0)
                {
                    state.Containers.Add(saved);
                }
            }
        }

        private static ItemState CaptureItem(Item item)
        {
            var saved = new ItemState
            {
                Id = item.info.itemid,
                Amount = item.amount,
                Position = item.position,
                Skin = item.skin,
                Condition = item.condition,
                MaxCondition = item.maxCondition,
                Fuel = item.fuel,
                BlueprintTarget = item.blueprintTarget,
                Name = item.name,
                Text = item.text,
                Flags = (int)item.flags,
                DataInt = item.instanceData?.dataInt ?? 0,
                DataFloat = item.instanceData?.dataFloat ?? 0f
            };

            if (item.contents != null && item.contents.itemList != null)
            {
                saved.Contents = new List<ItemState>(item.contents.itemList.Count);
                for (int i = 0; i < item.contents.itemList.Count; i++)
                {
                    saved.Contents.Add(CaptureItem(item.contents.itemList[i]));
                }
            }

            return saved;
        }

        private static bool Restore(Minicopter mini, MiniState state)
        {
            mini.skinID = state.Skin;
            if (state.Health > 0f)
            {
                mini.SetHealth(state.Health);
            }

            StorageContainer tank = GetFuelTank(mini);
            var counts = new Dictionary<string, int>();
            var targets = new Dictionary<string, StorageContainer>();
            List<StorageContainer> containers = GetContainers(mini);
            for (int i = 0; i < containers.Count; i++)
            {
                StorageContainer storage = containers[i];
                targets[ContainerKey(storage, tank, counts)] = storage;
            }

            if (state.Containers != null)
            {
                for (int i = 0; i < state.Containers.Count; i++)
                {
                    ContainerState saved = state.Containers[i];
                    StorageContainer storage;
                    if (saved == null || !targets.TryGetValue(saved.Key, out storage) || storage.inventory == null)
                    {
                        return false;
                    }

                    if (saved.Items == null)
                    {
                        continue;
                    }

                    for (int j = 0; j < saved.Items.Count; j++)
                    {
                        ItemState itemData = saved.Items[j];
                        Item item = RestoreItem(itemData);
                        if (item == null || !item.MoveToContainer(storage.inventory, itemData.Position))
                        {
                            item?.Remove();
                            return false;
                        }
                    }
                }
            }

            mini.SendNetworkUpdateImmediate();
            return true;
        }

        private static Item RestoreItem(ItemState saved)
        {
            Item item = ItemManager.CreateByItemID(saved.Id, saved.Amount, saved.Skin);
            if (item == null)
            {
                return null;
            }

            item.condition = saved.Condition;
            item.maxCondition = saved.MaxCondition;
            item.fuel = saved.Fuel;
            item.blueprintTarget = saved.BlueprintTarget;
            item.name = saved.Name;
            item.text = saved.Text;
            item.flags = (Item.Flag)saved.Flags;
            if (saved.DataInt != 0 || saved.DataFloat != 0f)
            {
                item.instanceData = new ProtoBuf.Item.InstanceData
                {
                    ShouldPool = false,
                    dataInt = saved.DataInt,
                    dataFloat = saved.DataFloat
                };
            }

            if (saved.Contents != null && saved.Contents.Count > 0)
            {
                int capacity = saved.Contents.Count;
                for (int i = 0; i < saved.Contents.Count; i++)
                {
                    capacity = Math.Max(capacity, saved.Contents[i].Position + 1);
                }

                if (item.contents == null)
                {
                    item.contents = new ItemContainer();
                    item.contents.ServerInitialize(item, capacity);
                    item.contents.GiveUID();
                }
                else
                {
                    item.contents.capacity = Math.Max(item.contents.capacity, capacity);
                }

                for (int i = 0; i < saved.Contents.Count; i++)
                {
                    ItemState childData = saved.Contents[i];
                    Item child = RestoreItem(childData);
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

        private void KillIntentionally(Minicopter mini)
        {
            if (mini == null || mini.IsDestroyed)
            {
                return;
            }

            if (mini.net != null)
            {
                intentionalKills.Add(mini.net.ID.Value);
            }

            List<StorageContainer> containers = GetContainers(mini);
            for (int i = 0; i < containers.Count; i++)
            {
                ItemContainer inv = containers[i].inventory;
                if (inv == null || inv.itemList == null)
                {
                    continue;
                }

                for (int j = inv.itemList.Count - 1; j >= 0; j--)
                {
                    inv.itemList[j].Remove();
                }
            }

            mini.Kill();
        }

        private void Say(BasePlayer player, string key, params object[] args)
        {
            string code = lang.GetLanguage(player.UserIDString) ?? "en";
            string text = lang.GetMessageByLanguage(key, this,
                code.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : code);
            SendReply(player, args == null || args.Length == 0 ? text : string.Format(CultureInfo.InvariantCulture, text, args));
        }

        #endregion
    }
}
