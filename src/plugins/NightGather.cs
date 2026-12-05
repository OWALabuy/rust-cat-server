using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Oxide.Plugins
{
    [Info("Night Gather", "OWALabuy", "1.0.0")]
    [Description("Boosts selected resources gathered by players during the night.")]
    public class NightGather : RustPlugin
    {
        private sealed class GatherConfig
        {
            [JsonProperty("Enabled")]
            public bool Enabled = true;

            [JsonProperty("Night multiplier")]
            public int NightMultiplier = 5;

            [JsonProperty("Affected item shortnames", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<string> Shortnames = new List<string>
            {
                "wood", "stones", "metal.ore", "sulfur.ore"
            };
        }

        private GatherConfig settings;
        private HashSet<string> affectedItems = new HashSet<string>(StringComparer.Ordinal);
        private bool? lastNight;
        private Timer checkTimer;

        protected override void LoadDefaultConfig()
        {
            settings = new GatherConfig();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<GatherConfig>() ?? new GatherConfig();
                if (settings.NightMultiplier < 1 || settings.NightMultiplier > 10 ||
                    settings.Shortnames == null || settings.Shortnames.Count == 0)
                {
                    throw new InvalidOperationException("Night multiplier must be 1-10 and the item list must not be empty.");
                }

                var items = new HashSet<string>(StringComparer.Ordinal);
                var cleaned = new List<string>(settings.Shortnames.Count);
                for (int i = 0; i < settings.Shortnames.Count; i++)
                {
                    string raw = settings.Shortnames[i];
                    if (string.IsNullOrWhiteSpace(raw))
                    {
                        throw new InvalidOperationException("Item shortnames must not be blank.");
                    }

                    string trimmed = raw.Trim();
                    if (items.Add(trimmed))
                    {
                        cleaned.Add(trimmed);
                    }
                }

                settings.Shortnames = cleaned;
                affectedItems = items;
            }
            catch (Exception ex)
            {
                PrintError("Invalid NightGather config: " + ex.Message);
                settings = new GatherConfig { Enabled = false };
                affectedItems = new HashSet<string>(StringComparer.Ordinal);
            }
        }

        protected override void SaveConfig() => Config.WriteObject(settings, true);

        private void OnServerInitialized()
        {
            if (TOD_Sky.Instance != null)
            {
                lastNight = TOD_Sky.Instance.IsNight;
            }
            checkTimer = timer.Every(1f, CheckDayNight);
        }

        private void Unload()
        {
            checkTimer?.Destroy();
            checkTimer = null;
        }

        private void CheckDayNight()
        {
            TOD_Sky sky = TOD_Sky.Instance;
            if (!settings.Enabled || sky == null)
            {
                return;
            }

            bool night = sky.IsNight;
            if (lastNight == night)
            {
                return;
            }

            bool announce = lastNight.HasValue;
            lastNight = night;
            if (!announce)
            {
                return;
            }

            AnnounceTransition(night);
        }

        private void AnnounceTransition(bool night)
        {
            string resources = string.Join(", ", settings.Shortnames);
            string zh = night
                ? $"夜晚到来：指定资源手动采集现为 {settings.NightMultiplier} 倍（{resources}）。"
                : "白天到来：夜间采集加成已结束，手动采集恢复原倍。";
            string en = night
                ? $"Night has begun: manual gathering is now {settings.NightMultiplier}x for {resources}."
                : "Day has begun: night gathering bonuses ended; manual gathering is back to normal.";

            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                if (player == null || !player.IsConnected || player.IsNpc)
                {
                    continue;
                }

                string language = lang.GetLanguage(player.UserIDString) ?? "en";
                SendReply(player, language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? zh : en);
            }
        }

        private void OnDispenserGather(ResourceDispenser dispenser, BasePlayer player, Item item) =>
            ApplyNightMultiplier(player, item);

        private void OnDispenserBonus(ResourceDispenser dispenser, BasePlayer player, Item item) =>
            ApplyNightMultiplier(player, item);

        private void OnCollectiblePickedup(CollectibleEntity collectible, BasePlayer player, Item item) =>
            ApplyNightMultiplier(player, item);

        private void ApplyNightMultiplier(BasePlayer player, Item item)
        {
            if (!settings.Enabled || player == null || !player.IsConnected ||
                item?.info == null || item.amount < 1 || !affectedItems.Contains(item.info.shortname))
            {
                return;
            }

            TOD_Sky sky = TOD_Sky.Instance;
            if (sky == null || !sky.IsNight)
            {
                return;
            }

            if (item.amount <= int.MaxValue / settings.NightMultiplier)
            {
                item.amount *= settings.NightMultiplier;
            }
        }

        [ConsoleCommand("nightgather.status")]
        private void Status(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2)
            {
                return;
            }

            TOD_Sky sky = TOD_Sky.Instance;
            arg.ReplyWith(
                $"enabled={settings.Enabled} night={(sky != null && sky.IsNight)} multiplier={settings.NightMultiplier} items={string.Join(",", affectedItems)}");
        }
    }
}
