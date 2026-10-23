using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Oxide.Plugins
{
    [Info("Night Gather", "OWALabuy", "0.2.2")]
    [Description("Boosts selected resources gathered by players during the night.")]
    public class NightGather : RustPlugin
    {
        private sealed class GatherConfig
        {
            [JsonProperty("Enabled")]
            public bool Enabled = true;

            [JsonProperty("Night multiplier")]
            public int NightMultiplier = 5;

            [JsonProperty("Affected item shortnames")]
            public List<string> Shortnames = new List<string>
            {
                "wood", "stones", "metal.ore", "sulfur.ore"
            };
        }

        private GatherConfig settings;
        private HashSet<string> affectedItems;
        private bool? lastNight;

        private void OnServerInitialized()
        {
            if (TOD_Sky.Instance != null) lastNight = TOD_Sky.Instance.IsNight;
            timer.Every(1f, CheckDayNight);
        }

        private void CheckDayNight()
        {
            var sky = TOD_Sky.Instance;
            if (announcementsStopped || !settings.Enabled || sky == null) return;
            bool night = sky.IsNight;
            if (lastNight == night) return;
            bool announce = lastNight.HasValue;
            lastNight = night;
            if (!announce) return;
            BeginDayAnnouncement(night);
        }
        // BEGIN NIGHT GATHER ANNOUNCEMENT
        private bool announcementsStopped, dayAnnouncementScheduled;
        private int dayAnnouncementTicket, dayAnnouncementFrame = -1, dayAnnouncementRemaining, dayAnnouncementCursor;
        private string dayAnnouncementZh, dayAnnouncementEn;
        private HashSet<BasePlayer> dayAnnouncementSent;
        private void BeginDayAnnouncement(bool night)
        {
            if (announcementsStopped) return;
            string resources = string.Join(", ", settings.Shortnames);
            dayAnnouncementZh = night ? $"夜晚到来：指定资源手动采集现为 {settings.NightMultiplier} 倍（{resources}）。" : "白天到来：夜间采集加成已结束，手动采集恢复原倍。";
            dayAnnouncementEn = night ? $"Night has begun: manual gathering is now {settings.NightMultiplier}x for {resources}." : "Day has begun: night gathering bonuses ended; manual gathering is back to normal.";
            dayAnnouncementRemaining = BasePlayer.activePlayerList.Count; dayAnnouncementSent = new HashSet<BasePlayer>();
            dayAnnouncementTicket++; dayAnnouncementScheduled = false; ScheduleDayAnnouncement();
        }
        private void ScheduleDayAnnouncement()
        {
            if (announcementsStopped || dayAnnouncementScheduled || dayAnnouncementRemaining == 0) return;
            dayAnnouncementScheduled = true; int ticket = ++dayAnnouncementTicket;
            timer.Once(.02f, () => ContinueDayAnnouncement(ticket));
        }
        private void ContinueDayAnnouncement(int ticket)
        {
            if (announcementsStopped || ticket != dayAnnouncementTicket || !dayAnnouncementScheduled) return;
            dayAnnouncementScheduled = false;
            if (dayAnnouncementFrame == UnityEngine.Time.frameCount) { ScheduleDayAnnouncement(); return; }
            dayAnnouncementFrame = UnityEngine.Time.frameCount;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int visited = 0; visited < 16 && dayAnnouncementRemaining > 0 && (visited == 0 || clock.Elapsed.TotalMilliseconds < 1d); visited++)
            {
                int count = BasePlayer.activePlayerList.Count;
                if (count == 0) { dayAnnouncementRemaining = 0; break; }
                if (dayAnnouncementCursor >= count) dayAnnouncementCursor = 0;
                var player = BasePlayer.activePlayerList[dayAnnouncementCursor++]; dayAnnouncementRemaining--;
                if (player == null || !player.IsConnected || player.IsNpc || !dayAnnouncementSent.Add(player)) continue;
                bool zh = lang.GetLanguage(player.UserIDString).StartsWith("zh", StringComparison.OrdinalIgnoreCase);
                SendReply(player, zh ? dayAnnouncementZh : dayAnnouncementEn);
            }
            if (dayAnnouncementRemaining == 0) dayAnnouncementSent = null;
            ScheduleDayAnnouncement();
        }
        private void Unload()
        {
            announcementsStopped = true; dayAnnouncementTicket++; dayAnnouncementRemaining = 0; dayAnnouncementScheduled = false; dayAnnouncementSent = null;
        }
        // END NIGHT GATHER ANNOUNCEMENT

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
                if (settings.NightMultiplier < 1 || settings.NightMultiplier > 10 || settings.Shortnames == null || settings.Shortnames.Count == 0)
                    throw new Exception("Night multiplier must be 1-10 and the item list must not be empty.");

                affectedItems = new HashSet<string>(StringComparer.Ordinal);
                foreach (string shortname in settings.Shortnames)
                {
                    if (string.IsNullOrWhiteSpace(shortname)) throw new Exception("Item shortnames must not be blank.");
                    affectedItems.Add(shortname.Trim());
                }
            }
            catch (Exception e)
            {
                PrintError("Invalid NightGather config: " + e.Message);
                settings = new GatherConfig { Enabled = false };
                affectedItems = new HashSet<string>(StringComparer.Ordinal);
            }
        }

        protected override void SaveConfig() => Config.WriteObject(settings, true);

        private void OnDispenserGather(ResourceDispenser dispenser, BasePlayer player, Item item)
        {
            ApplyNightMultiplier(player, item);
        }

        private void OnDispenserBonus(ResourceDispenser dispenser, BasePlayer player, Item item)
        {
            ApplyNightMultiplier(player, item);
        }

        private void OnCollectiblePickedup(CollectibleEntity collectible, BasePlayer player, Item item)
        {
            ApplyNightMultiplier(player, item);
        }

        private void ApplyNightMultiplier(BasePlayer player, Item item)
        {
            if (!settings.Enabled || player == null || !player.IsConnected || item?.info == null || item.amount < 1 ||
                !affectedItems.Contains(item.info.shortname)) return;

            TOD_Sky sky = TOD_Sky.Instance;
            if (sky == null || !sky.IsNight) return;

            if (item.amount <= int.MaxValue / settings.NightMultiplier)
                item.amount *= settings.NightMultiplier;
        }

        [ConsoleCommand("nightgather.status")]
        private void Status(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2) return;
            TOD_Sky sky = TOD_Sky.Instance;
            arg.ReplyWith($"enabled={settings.Enabled} night={(sky != null && sky.IsNight)} multiplier={settings.NightMultiplier} items={string.Join(",", affectedItems)}");
        }
    }
}
