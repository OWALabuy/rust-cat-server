using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Oxide.Plugins
{
    [Info("PublicUtilities", "OWALabuy", "0.1.0")]
    [Description("Maintains native public power and water without creating consumable items.")]
    public class PublicUtilities : RustPlugin
    {
        private Settings settings;
        private readonly HashSet<WaterTreatmentWaterTank> tanks = new HashSet<WaterTreatmentWaterTank>();
        private readonly List<Item> realFuses = new List<Item>();
        private bool stopped;
        private bool ownsPower;
        private bool powerConflict;
        private int previousSimulation;
        private int lastSimulation;
        private Timer maintainTimer;

        private class Settings
        {
            [JsonProperty("Enabled")] public bool Enabled = false;
            [JsonProperty("Maintain power")] public bool Power = true;
            [JsonProperty("Maintain water")] public bool Water = true;
            // Zero uses all native fuse sockets, including maximum powerline output.
            [JsonProperty("Target power stage (0 = full power)")] public int Stage = 0;
            [JsonProperty("Check interval seconds")] public float Interval = 30f;
        }

        protected override void LoadDefaultConfig() { settings = new Settings(); SaveConfig(); }
        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<Settings>();
                if (settings == null || settings.Stage < 0 || float.IsNaN(settings.Interval) ||
                    float.IsInfinity(settings.Interval) || settings.Interval < 5f || settings.Interval > 300f)
                    throw new Exception("Invalid stage or interval (must be 5 to 300 seconds).");
            }
            catch (Exception ex)
            {
                settings = new Settings();
                PrintError("Configuration rejected; maintenance disabled. " + ex.Message);
            }
        }
        protected override void SaveConfig() { Config.WriteObject(settings, true); }

        private void Init()
        {
            if (settings == null || !settings.Enabled)
            {
                Unsubscribe(nameof(OnEntitySpawned));
                Unsubscribe(nameof(OnEntityKill));
            }
        }

        private void OnServerInitialized()
        {
            if (settings == null || !settings.Enabled)
            {
                Puts("Enabled=False; entity hooks and maintenance timer skipped. Use publicutilities.status for diagnostics.");
                return;
            }
            foreach (BaseNetworkable entity in BaseNetworkable.serverEntities)
            {
                var tank = entity as WaterTreatmentWaterTank;
                if (tank != null && !tank.IsDestroyed) tanks.Add(tank);
            }
            Maintain();
            maintainTimer = timer.Every(settings.Interval, Maintain);
            Puts($"Enabled={settings.Enabled}, power={settings.Power}, water={settings.Water}, tanks={tanks.Count}. Use publicutilities.status for diagnostics.");
            if (settings.Water && tanks.Count == 0)
                PrintWarning("No native water treatment tanks found; water maintenance will wait for spawned tanks.");
        }

        private void OnEntitySpawned(BaseNetworkable entity)
        {
            var tank = entity as WaterTreatmentWaterTank;
            if (tank == null) return;
            NextTick(() =>
            {
                if (stopped || tank == null || tank.IsDestroyed) return;
                tanks.Add(tank);
                Maintain();
            });
        }
        private void OnEntityKill(BaseNetworkable entity)
        {
            var tank = entity as WaterTreatmentWaterTank;
            if (tank != null) tanks.Remove(tank);
        }

        private void Maintain()
        {
            if (stopped || !settings.Enabled) return;
            if (settings.Power && !powerConflict && Powergrid.enabled)
                MaintainPower();
            if (!settings.Water || !Powergrid.enabled || PowergridManager.GetCurrentStage(true) <= 0) return;
            float maximum = WaterTreatmentWaterTank.maximumPressure;
            if (float.IsNaN(maximum) || float.IsInfinity(maximum) || maximum <= 0f) return;
            tanks.RemoveWhere(t => t == null || t.IsDestroyed);
            foreach (var tank in tanks)
            {
                // Do not reset IO, gearboxes or inventories; native ticking updates flow and gauges.
                if (tank.Pressure >= maximum) continue;
                tank.Pressure = maximum;
                tank.timeSinceLastPressureIncrease = 0f;
            }
        }

        private void MaintainPower()
        {
            var manager = PowergridManager.ServerInstance;
            if (manager == null || manager.IsDestroyed) return;
            int target;
            if (settings.Stage == 0)
            {
                target = manager.Server_GetFuseSocketsCount();
                if (target <= 0) return; // Maps without a power plant are not force-enabled.
            }
            else
            {
                var stages = PowergridStageConfig.instance;
                PowergridStageConfig.StageData data;
                if (stages == null || settings.Stage > stages.GetNumberOfStages() ||
                    !stages.TryGetStageDataForStage(settings.Stage, out data)) return;
                target = data.requiredFuses;
                if (target <= 0 || target > manager.Server_GetFuseSocketsCount()) return;
            }

            int current = Powergrid.simulatePowerPlantFuses;
            if (ownsPower && current != lastSimulation)
            {
                powerConflict = true;
                ownsPower = false;
                PrintWarning("Power simulation changed externally; power maintenance suspended until reload. External value preserved.");
                return;
            }
            if (!ownsPower)
            {
                previousSimulation = current;
                lastSimulation = current;
                ownsPower = true;
            }
            // Real player fuses still count; add only the deficit above the pre-existing simulation.
            realFuses.Clear();
            PowergridManager.Server_GatherInsertedFuses(realFuses);
            int realCount = realFuses.Count;
            realFuses.Clear();
            long desired = Math.Max((long)previousSimulation, (long)target - realCount);
            if (desired > int.MaxValue || desired < int.MinValue) return;
            lastSimulation = (int)desired;
            if (current != lastSimulation) Powergrid.simulatePowerPlantFuses = lastSimulation;
            // The native manager propagates stage changes through its own budgeted work queue.
        }

        [ConsoleCommand("publicutilities.status")]
        private void Status(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && !arg.IsAdmin) return;
            var manager = PowergridManager.ServerInstance;
            string power = manager == null ? "manager missing" :
                $"stage={manager.CurrentStage}, effective fuses={manager.Server_GetPowerPlantInsertedFuses()}, sockets={manager.Server_GetFuseSocketsCount()}";
            arg.ReplyWith($"PublicUtilities enabled={settings.Enabled}, power={settings.Power}, water={settings.Water}, target={settings.Stage}, grid enabled={Powergrid.enabled}\n" +
                $"Power: {power}, simulation={Powergrid.simulatePowerPlantFuses}, owned={ownsPower}, conflict={powerConflict}\n" +
                $"Water: tanks={tanks.Count}, public flow/min={WaterTreatmentFlowRateBroadcast.WaterTreatmentBroadcastFlowRate:0.##}");
        }

        private void Unload()
        {
            stopped = true;
            maintainTimer?.Destroy();
            maintainTimer = null;
            if (ownsPower && Powergrid.simulatePowerPlantFuses == lastSimulation)
                Powergrid.simulatePowerPlantFuses = previousSimulation;
            ownsPower = false;
            tanks.Clear();
            // Water pressure naturally decays; resetting it would destroy players' existing input.
        }
    }
}
