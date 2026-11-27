using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace Oxide.Plugins
{
    [Info("CarbonOvenQueueCompatibility", "OWALabuy", "0.1.0")]
    [Description("Restores native oven ticks for the identified incompatible Carbon build.")]
    public sealed class CarbonOvenQueueCompatibility : RustPlugin
    {
        private const string CoreModule = "b3d1593e-5940-42dc-92f0-4a8fe3951a2a";
        private const string HookModule = "5aee23aa-9f36-4a3d-98ef-0ca6a0940069";
        private const string BrokenPrefixType = "Carbon.Hooks.Category_Fixes+Fixes_ItemCrafter+IOvenSmeltSpeedMultiplier";
        private const int MaximumQueuedOvens = 256;
        private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        private void OnServerInitialized()
        {
            var core = Carbon.Community.Runtime?.Core;
            var networkable = typeof(BaseNetworkable);
            if (core == null || core.GetType().Module.ModuleVersionId.ToString() != CoreModule ||
                networkable.GetMethod("get_prefabID", Members) != null ||
                networkable.GetField("prefabID", Members)?.FieldType != typeof(uint))
                return;

            try
            {
                RestoreNativeQueue(core);
            }
            catch (Exception ex)
            {
                PrintError("Native oven recovery failed: " + ex);
            }
        }

        private void RestoreNativeQueue(object core)
        {
            var coreType = core.GetType();
            if (!IsDisabled(coreType.GetField("OvenSpeedMultiplier", Members), core) ||
                !IsDisabled(coreType.GetField("OvenBlacklistSpeedMultiplier", Members), core))
            {
                PrintWarning("Native oven recovery requires both Carbon oven speed settings to be disabled.");
                return;
            }

            var queue = BaseOven.cookQueue;
            var target = AccessTools.DeclaredMethod(queue.GetType(), "RunJob", new[] { typeof(BaseOven) });
            var patches = target == null ? null : Harmony.GetPatchInfo(target);
            var broken = patches?.Prefixes.Select(p => p.PatchMethod).Where(IsBrokenPrefix).ToArray();
            if (broken == null || broken.Length == 0) return;
            if (broken.Length != 1)
                throw new InvalidOperationException("Ambiguous Carbon oven prefixes.");

            var workList = AccessTools.Field(queue.GetType(), "workList")?.GetValue(queue) as ListHashSet<BaseOven>;
            var clock = AccessTools.Field(typeof(BaseOven), "lastCookUpdate");
            if (workList == null || clock?.FieldType != typeof(TimeSince) || workList.Count > MaximumQueuedOvens)
                throw new InvalidOperationException("Oven queue or clock unavailable, or queue exceeds the recovery limit.");

            // Dropping the blocked interval avoids replaying it as one oversized native batch.
            TimeSince fresh = 0f;
            int reset = 0;
            for (int i = 0; i < workList.Count; i++)
            {
                var oven = workList[i];
                if (oven == null || oven.IsDestroyed) continue;
                clock.SetValue(oven, fresh);
                reset++;
            }

            new Harmony("rustpve.compat.oven-queue.v1").Unpatch(target, broken[0]);
            if (Harmony.GetPatchInfo(target)?.Prefixes.Any(p => IsBrokenPrefix(p.PatchMethod)) == true)
                throw new InvalidOperationException("The incompatible Carbon prefix is still installed.");
            Puts($"Native oven queue restored for this process. Restarted {reset} tick clocks.");
        }

        private static bool IsDisabled(FieldInfo setting, object core)
            => setting?.GetValue(core) is float value && value == -1f;

        private static bool IsBrokenPrefix(MethodInfo prefix)
            => prefix?.Name == "Prefix" && prefix.DeclaringType?.FullName == BrokenPrefixType &&
               prefix.Module.ModuleVersionId.ToString() == HookModule;
    }
}
