using UnityEngine;

namespace Oxide.Plugins
{
    [Info("TrainRocketDamage", "OWALabuy", "0.1.0")]
    [Description("Allow player HV rockets to damage ordinary unowned railway wagons under TruePVE.")]
    public class TrainRocketDamage : RustPlugin
    {
        private const string HvRocketPrefab = "assets/prefabs/ammo/rocket/rocket_hv.prefab";
        private bool ready;

        private void OnServerInitialized()
        {
            var prefab = GameManager.server.FindPrefab(HvRocketPrefab);
            ready = prefab != null && prefab.GetComponent<TimedExplosive>() != null;
            if (!ready) PrintError("HV rocket prefab unavailable; train damage exception disabled.");
            else Puts("Player HV rocket damage to ordinary unowned wagons enabled; engines and owned/event trains retain protection.");
        }

        private object CanEntityTakeDamage(BaseEntity victim, HitInfo hit)
        {
            // Native wagons have OwnerID=0; ArmoredTrainEvent assigns a nonzero token before Spawn.
            // No broad vehicle rule: passengers, buildings and everything outside this target remain with TruePVE.
            if (!ready || !(victim is TrainCar) || victim is TrainEngine || victim.IsDestroyed || victim.OwnerID != 0 || hit == null)
                return null;
            if (!(hit.Initiator is BasePlayer player) || player.IsNpc || player.IsDestroyed ||
                hit.WeaponPrefab == null || hit.WeaponPrefab.PrefabName != HvRocketPrefab)
                return null;
            return true;
        }

        private void Unload() { ready = false; }
    }
}
