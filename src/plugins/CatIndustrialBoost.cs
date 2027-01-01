using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("CatIndustrialBoost", "OWALabuy", "1.0.0")]
    [Description("Boosts native industrial conveyors and crafters via configurable per-move stack cap and server ConVars with live rescheduling.")]
    public class CatIndustrialBoost : RustPlugin
    {
        private PluginConfig _config;
        private bool _configLoadFailed;
        private bool _initialized;

        private readonly Dictionary<ulong, int> _originalMaxStackSizes = new Dictionary<ulong, int>();

        private bool _ownsConveyorFreq;
        private float _prevConveyorFreq;
        private float _setConveyorFreq;

        private bool _ownsMaxStacks;
        private int _prevMaxStacks;
        private int _setMaxStacks;

        private bool _ownsFrameBudget;
        private float _prevFrameBudget;
        private float _setFrameBudget;

        private bool _ownsCrafterFreq;
        private float _prevCrafterFreq;
        private float _setCrafterFreq;

        #region Config

        private class PluginConfig
        {
            [JsonProperty("Enabled")]
            public bool Enabled = true;

            [JsonProperty("Conveyor Max Stack Size Per Move")]
            public int ConveyorMaxStackSizePerMove = 2000;

            [JsonProperty("Apply Server ConVars")]
            public bool ApplyServerConVars = true;

            [JsonProperty("Conveyor Move Frequency Seconds")]
            public float ConveyorMoveFrequencySeconds = 1.5f;

            [JsonProperty("Max Item Stacks Moved Per Tick")]
            public int MaxItemStacksMovedPerTick = 24;

            [JsonProperty("Industrial Frame Budget Ms")]
            public float IndustrialFrameBudgetMs = 1.0f;

            [JsonProperty("Manage Industrial Crafter Frequency")]
            public bool ManageIndustrialCrafterFrequency = true;

            [JsonProperty("Industrial Crafter Frequency Seconds")]
            public float IndustrialCrafterFrequencySeconds = 2.0f;

            [JsonProperty("Reschedule Active Entities On Load")]
            public bool RescheduleActiveEntitiesOnLoad = true;
        }

        protected override void LoadDefaultConfig()
        {
            _config = new PluginConfig();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            _configLoadFailed = false;
            try
            {
                _config = Config.ReadObject<PluginConfig>();
                if (_config == null)
                {
                    _configLoadFailed = true;
                    PrintError("CatIndustrialBoost config deserialized to null; using in-memory defaults without overwriting disk config.");
                    _config = new PluginConfig();
                }
            }
            catch (Exception ex)
            {
                _configLoadFailed = true;
                PrintError("Invalid CatIndustrialBoost config; using in-memory defaults without overwriting disk config: " + ex.Message);
                _config = new PluginConfig();
            }

            SanitizeConfig();
        }

        protected override void SaveConfig()
        {
            if (_configLoadFailed)
            {
                return;
            }

            Config.WriteObject(_config, true);
        }

        private void SanitizeConfig()
        {
            _config.ConveyorMaxStackSizePerMove = Mathf.Clamp(_config.ConveyorMaxStackSizePerMove, 1, 100000);
            _config.MaxItemStacksMovedPerTick = Mathf.Clamp(_config.MaxItemStacksMovedPerTick, 1, 256);

            if (float.IsNaN(_config.ConveyorMoveFrequencySeconds) || float.IsInfinity(_config.ConveyorMoveFrequencySeconds))
            {
                _config.ConveyorMoveFrequencySeconds = 1.5f;
            }
            _config.ConveyorMoveFrequencySeconds = Mathf.Clamp(_config.ConveyorMoveFrequencySeconds, 0.25f, 60f);

            if (float.IsNaN(_config.IndustrialFrameBudgetMs) || float.IsInfinity(_config.IndustrialFrameBudgetMs))
            {
                _config.IndustrialFrameBudgetMs = 1.0f;
            }
            _config.IndustrialFrameBudgetMs = Mathf.Clamp(_config.IndustrialFrameBudgetMs, 0.25f, 10f);

            if (float.IsNaN(_config.IndustrialCrafterFrequencySeconds) || float.IsInfinity(_config.IndustrialCrafterFrequencySeconds))
            {
                _config.IndustrialCrafterFrequencySeconds = 2.0f;
            }
            _config.IndustrialCrafterFrequencySeconds = Mathf.Clamp(_config.IndustrialCrafterFrequencySeconds, 0.5f, 60f);
        }

        #endregion

        #region Lifecycle & Hooks

        private void Init()
        {
            if (_config == null || !_config.Enabled)
            {
                Unsubscribe(nameof(OnEntitySpawned));
                Unsubscribe(nameof(OnEntityKill));
            }
        }

        private void OnServerInitialized()
        {
            _initialized = true;
            if (_config == null || !_config.Enabled)
            {
                Puts("Enabled=False; industrial boost skipped. Use industrialboost.status for diagnostics.");
                return;
            }

            ApplyAll(rescheduleActive: _config.RescheduleActiveEntitiesOnLoad, out int conveyors, out int rescheduledConveyors, out int rescheduledCrafters);
            Puts(
                $"Enabled: MaxStackSizePerMove={_config.ConveyorMaxStackSizePerMove}, " +
                $"conveyorFreq={ConVar.Server.conveyorMoveFrequency:0.##}s, " +
                $"maxStacks/tick={ConVar.Server.maxItemStacksMovedPerTickIndustrial}, " +
                $"budget={ConVar.Server.industrialFrameBudgetMs:0.##}ms, " +
                $"crafterFreq={ConVar.Server.industrialCrafterFrequency:0.##}s | " +
                $"conveyors={conveyors} (rescheduled={rescheduledConveyors}), crafters rescheduled={rescheduledCrafters}.");
        }

        private void OnEntitySpawned(BaseNetworkable entity)
        {
            IndustrialConveyor conveyor = entity as IndustrialConveyor;
            if (conveyor == null)
            {
                return;
            }

            if (_config == null || !_config.Enabled || conveyor.IsDestroyed || conveyor.net == null)
            {
                return;
            }

            ApplyConveyorStackLimit(conveyor);
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            IndustrialConveyor conveyor = entity as IndustrialConveyor;
            if (conveyor == null || conveyor.net == null)
            {
                return;
            }

            _originalMaxStackSizes.Remove(conveyor.net.ID.Value);
        }

        private void Unload()
        {
            try
            {
                RestoreConveyors();
                bool conveyorFreqRestored;
                bool crafterFreqRestored;
                RestoreConVars(out conveyorFreqRestored, out crafterFreqRestored);

                if (_initialized && (conveyorFreqRestored || crafterFreqRestored))
                {
                    RescheduleActiveEntities(conveyorFreqRestored, crafterFreqRestored, out _, out _);
                }
            }
            catch (Exception ex)
            {
                PrintError("Error during CatIndustrialBoost Unload restore: " + ex);
            }
            finally
            {
                _originalMaxStackSizes.Clear();
                _ownsConveyorFreq = false;
                _ownsMaxStacks = false;
                _ownsFrameBudget = false;
                _ownsCrafterFreq = false;
                _initialized = false;
            }
        }

        #endregion

        #region Core Logic

        private void ApplyAll(bool rescheduleActive, out int totalConveyors, out int rescheduledConveyors, out int rescheduledCrafters)
        {
            totalConveyors = 0;
            rescheduledConveyors = 0;
            rescheduledCrafters = 0;

            bool applyConveyorFreq = false;
            bool applyCrafterFreq = false;

            if (_config.ApplyServerConVars)
            {
                ApplyConVars(out applyConveyorFreq, out applyCrafterFreq);
            }

            List<IndustrialConveyor> conveyorsToReschedule = new List<IndustrialConveyor>();
            List<IndustrialCrafter> craftersToReschedule = new List<IndustrialCrafter>();

            foreach (BaseNetworkable entity in BaseNetworkable.serverEntities)
            {
                if (entity == null || entity.IsDestroyed || entity.net == null)
                {
                    continue;
                }

                IndustrialConveyor conveyor = entity as IndustrialConveyor;
                if (conveyor != null)
                {
                    ApplyConveyorStackLimit(conveyor);
                    totalConveyors++;
                    if (rescheduleActive && applyConveyorFreq && conveyor.IsOn())
                    {
                        conveyorsToReschedule.Add(conveyor);
                    }
                    continue;
                }

                if (rescheduleActive && applyCrafterFreq)
                {
                    IndustrialCrafter crafter = entity as IndustrialCrafter;
                    if (crafter != null && crafter.IsOn())
                    {
                        craftersToReschedule.Add(crafter);
                    }
                }
            }

            for (int i = 0; i < conveyorsToReschedule.Count; i++)
            {
                if (RescheduleConveyor(conveyorsToReschedule[i]))
                {
                    rescheduledConveyors++;
                }
            }

            for (int i = 0; i < craftersToReschedule.Count; i++)
            {
                if (RescheduleCrafter(craftersToReschedule[i]))
                {
                    rescheduledCrafters++;
                }
            }
        }

        private void ApplyConveyorStackLimit(IndustrialConveyor conveyor)
        {
            ulong netId = conveyor.net.ID.Value;
            if (!_originalMaxStackSizes.ContainsKey(netId))
            {
                _originalMaxStackSizes[netId] = conveyor.MaxStackSizePerMove;
            }

            conveyor.MaxStackSizePerMove = _config.ConveyorMaxStackSizePerMove;
        }

        private void RestoreConveyors()
        {
            if (_originalMaxStackSizes.Count == 0 || BaseNetworkable.serverEntities == null)
            {
                return;
            }

            foreach (KeyValuePair<ulong, int> pair in _originalMaxStackSizes)
            {
                IndustrialConveyor conveyor = BaseNetworkable.serverEntities.Find(new NetworkableId(pair.Key)) as IndustrialConveyor;
                if (conveyor != null && !conveyor.IsDestroyed)
                {
                    conveyor.MaxStackSizePerMove = pair.Value;
                }
            }
        }

        private void ApplyConVars(out bool conveyorFreqManaged, out bool crafterFreqManaged)
        {
            conveyorFreqManaged = true;
            if (!_ownsConveyorFreq)
            {
                _prevConveyorFreq = ConVar.Server.conveyorMoveFrequency;
                _ownsConveyorFreq = true;
            }
            _setConveyorFreq = _config.ConveyorMoveFrequencySeconds;
            ConVar.Server.conveyorMoveFrequency = _setConveyorFreq;

            if (!_ownsMaxStacks)
            {
                _prevMaxStacks = ConVar.Server.maxItemStacksMovedPerTickIndustrial;
                _ownsMaxStacks = true;
            }
            _setMaxStacks = _config.MaxItemStacksMovedPerTick;
            ConVar.Server.maxItemStacksMovedPerTickIndustrial = _setMaxStacks;

            if (!_ownsFrameBudget)
            {
                _prevFrameBudget = ConVar.Server.industrialFrameBudgetMs;
                _ownsFrameBudget = true;
            }
            _setFrameBudget = _config.IndustrialFrameBudgetMs;
            ConVar.Server.industrialFrameBudgetMs = _setFrameBudget;

            crafterFreqManaged = _config.ManageIndustrialCrafterFrequency;
            if (crafterFreqManaged)
            {
                if (!_ownsCrafterFreq)
                {
                    _prevCrafterFreq = ConVar.Server.industrialCrafterFrequency;
                    _ownsCrafterFreq = true;
                }
                _setCrafterFreq = _config.IndustrialCrafterFrequencySeconds;
                ConVar.Server.industrialCrafterFrequency = _setCrafterFreq;
            }
        }

        private void RestoreConVars(out bool conveyorFreqRestored, out bool crafterFreqRestored)
        {
            conveyorFreqRestored = false;
            crafterFreqRestored = false;

            if (_ownsConveyorFreq && Mathf.Approximately(ConVar.Server.conveyorMoveFrequency, _setConveyorFreq))
            {
                if (!Mathf.Approximately(_prevConveyorFreq, ConVar.Server.conveyorMoveFrequency))
                {
                    ConVar.Server.conveyorMoveFrequency = _prevConveyorFreq;
                    conveyorFreqRestored = true;
                }
            }

            if (_ownsMaxStacks && ConVar.Server.maxItemStacksMovedPerTickIndustrial == _setMaxStacks)
            {
                ConVar.Server.maxItemStacksMovedPerTickIndustrial = _prevMaxStacks;
            }

            if (_ownsFrameBudget && Mathf.Approximately(ConVar.Server.industrialFrameBudgetMs, _setFrameBudget))
            {
                ConVar.Server.industrialFrameBudgetMs = _prevFrameBudget;
            }

            if (_ownsCrafterFreq && Mathf.Approximately(ConVar.Server.industrialCrafterFrequency, _setCrafterFreq))
            {
                if (!Mathf.Approximately(_prevCrafterFreq, ConVar.Server.industrialCrafterFrequency))
                {
                    ConVar.Server.industrialCrafterFrequency = _prevCrafterFreq;
                    crafterFreqRestored = true;
                }
            }
        }

        private void RescheduleActiveEntities(bool conveyors, bool crafters, out int conveyorCount, out int crafterCount)
        {
            conveyorCount = 0;
            crafterCount = 0;

            if (BaseNetworkable.serverEntities == null)
            {
                return;
            }

            List<IndustrialConveyor> activeConveyors = conveyors ? new List<IndustrialConveyor>() : null;
            List<IndustrialCrafter> activeCrafters = crafters ? new List<IndustrialCrafter>() : null;

            foreach (BaseNetworkable entity in BaseNetworkable.serverEntities)
            {
                if (entity == null || entity.IsDestroyed)
                {
                    continue;
                }

                if (activeConveyors != null)
                {
                    IndustrialConveyor conveyor = entity as IndustrialConveyor;
                    if (conveyor != null && conveyor.IsOn())
                    {
                        activeConveyors.Add(conveyor);
                        continue;
                    }
                }

                if (activeCrafters != null)
                {
                    IndustrialCrafter crafter = entity as IndustrialCrafter;
                    if (crafter != null && crafter.IsOn())
                    {
                        activeCrafters.Add(crafter);
                    }
                }
            }

            if (activeConveyors != null)
            {
                for (int i = 0; i < activeConveyors.Count; i++)
                {
                    if (RescheduleConveyor(activeConveyors[i]))
                    {
                        conveyorCount++;
                    }
                }
            }

            if (activeCrafters != null)
            {
                for (int i = 0; i < activeCrafters.Count; i++)
                {
                    if (RescheduleCrafter(activeCrafters[i]))
                    {
                        crafterCount++;
                    }
                }
            }
        }

        // Native IndustrialConveyor.OnFlagsChanged updates InvokeRandomized(scheduleMoveAction)
        // in-place (InvokeHandler replaces matching (sender, action) keys) without touching
        // filter outputs (Reserved9/Reserved10), Busy flags, or sending network updates.
        private static bool RescheduleConveyor(IndustrialConveyor conveyor)
        {
            if (conveyor == null || conveyor.IsDestroyed || !conveyor.IsOn())
            {
                return false;
            }

            BaseEntity.Flags current = conveyor.flags;
            conveyor.OnFlagsChanged(current & ~BaseEntity.Flags.On, current);
            return true;
        }

        private static bool RescheduleCrafter(IndustrialCrafter crafter)
        {
            if (crafter == null || crafter.IsDestroyed || !crafter.IsOn())
            {
                return false;
            }

            BaseEntity.Flags current = crafter.flags;
            crafter.OnFlagsChanged(current & ~BaseEntity.Flags.On, current);
            return true;
        }

        #endregion

        #region Admin Commands

        [ConsoleCommand("industrialboost.status")]
        private void CmdStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin)
            {
                return;
            }

            int totalConveyors = 0;
            int activeConveyors = 0;
            int strictConveyors = 0;
            int minStack = int.MaxValue;
            int maxStack = 0;
            int totalCrafters = 0;
            int activeCrafters = 0;

            if (BaseNetworkable.serverEntities != null)
            {
                foreach (BaseNetworkable entity in BaseNetworkable.serverEntities)
                {
                    if (entity == null || entity.IsDestroyed)
                    {
                        continue;
                    }

                    IndustrialConveyor conveyor = entity as IndustrialConveyor;
                    if (conveyor != null)
                    {
                        totalConveyors++;
                        if (conveyor.IsOn())
                        {
                            activeConveyors++;
                        }
                        if (conveyor.strictMode)
                        {
                            strictConveyors++;
                        }
                        if (conveyor.MaxStackSizePerMove < minStack)
                        {
                            minStack = conveyor.MaxStackSizePerMove;
                        }
                        if (conveyor.MaxStackSizePerMove > maxStack)
                        {
                            maxStack = conveyor.MaxStackSizePerMove;
                        }
                        continue;
                    }

                    IndustrialCrafter crafter = entity as IndustrialCrafter;
                    if (crafter != null)
                    {
                        totalCrafters++;
                        if (crafter.IsOn())
                        {
                            activeCrafters++;
                        }
                    }
                }
            }

            string stackRange = totalConveyors == 0 ? "n/a" : $"{minStack}..{maxStack}";
            arg.ReplyWith(
                $"CatIndustrialBoost enabled={_config.Enabled}, configLoadFailed={_configLoadFailed}, targetMaxStack={_config.ConveyorMaxStackSizePerMove}\n" +
                $"ConVars: conveyorMoveFrequency={ConVar.Server.conveyorMoveFrequency:0.##}s, " +
                $"maxItemStacksMovedPerTickIndustrial={ConVar.Server.maxItemStacksMovedPerTickIndustrial}, " +
                $"industrialFrameBudgetMs={ConVar.Server.industrialFrameBudgetMs:0.##}ms, " +
                $"industrialCrafterFrequency={ConVar.Server.industrialCrafterFrequency:0.##}s, " +
                $"strictTimeLimits={ConVar.Server.industrialTransferStrictTimeLimits}\n" +
                $"Entities: conveyors={totalConveyors} (active={activeConveyors}, strictMode={strictConveyors}, tracked={_originalMaxStackSizes.Count}, maxStackRange={stackRange}), " +
                $"crafters={totalCrafters} (active={activeCrafters})");
        }

        [ConsoleCommand("industrialboost.apply")]
        private void CmdApply(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin)
            {
                return;
            }

            if (_config == null || !_config.Enabled)
            {
                arg.ReplyWith("CatIndustrialBoost is disabled in config.");
                return;
            }

            ApplyAll(rescheduleActive: true, out int conveyors, out int rescheduledConveyors, out int rescheduledCrafters);
            arg.ReplyWith(
                $"CatIndustrialBoost re-applied: MaxStackSizePerMove={_config.ConveyorMaxStackSizePerMove}, " +
                $"conveyorFreq={ConVar.Server.conveyorMoveFrequency:0.##}s, " +
                $"maxStacks/tick={ConVar.Server.maxItemStacksMovedPerTickIndustrial}, " +
                $"budget={ConVar.Server.industrialFrameBudgetMs:0.##}ms, " +
                $"crafterFreq={ConVar.Server.industrialCrafterFrequency:0.##}s | " +
                $"conveyors={conveyors} (rescheduled={rescheduledConveyors}), crafters rescheduled={rescheduledCrafters}.");
        }

        #endregion
    }
}
