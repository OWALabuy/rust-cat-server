using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;

namespace Oxide.Plugins
{
    [Info("Night Vote", "OWALabuy", "1.0.0")]
    [Description("Vote before sunset to immediately advance to the following morning.")]
    public class NightVote : RustPlugin
    {
        private sealed class VoteConfig
        {
            [JsonProperty("Enabled")]
            public bool Enabled = true;

            [JsonProperty("Open this many in-game minutes before sunset")]
            public int LeadGameMinutes = 180;

            [JsonProperty("Next morning hour (0-12)")]
            public float MorningHour = 9f;
        }

        private VoteConfig settings;
        private readonly HashSet<ulong> yesVotes = new HashSet<ulong>();
        private DateTime voteDate = DateTime.MinValue;
        private bool voteOpen;
        private bool skySubscribed;
        private int voteGeneration;

        private Timer checkTimer;
        private Timer countTimer;

        protected override void LoadDefaultConfig()
        {
            settings = new VoteConfig();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<VoteConfig>() ?? new VoteConfig();
                if (settings.LeadGameMinutes < 1 || settings.LeadGameMinutes > 180 ||
                    float.IsNaN(settings.MorningHour) || float.IsInfinity(settings.MorningHour) ||
                    settings.MorningHour < 0f || settings.MorningHour >= 12f)
                {
                    throw new InvalidOperationException("LeadGameMinutes must be 1-180 and MorningHour must be 0-12.");
                }
            }
            catch (Exception ex)
            {
                PrintError("Invalid NightVote config: " + ex.Message);
                settings = new VoteConfig { Enabled = false };
            }
        }

        protected override void SaveConfig() => Config.WriteObject(settings, true);

        protected override void LoadDefaultMessages()
        {
            var en = new Dictionary<string, string>
            {
                ["OpenV2"] = "<color=#7EC8E3>[Ministry of Truth]</color> Unauthorized sunset detected. Type /vt to revise celestial history—{0} votes erase tonight and its 5x shift.",
                ["Count"] = "<color=#7EC8E3>[Ministry of Truth]</color> Revision petition: {0}/{1}.",
                ["Failed"] = "<color=#7EC8E3>[Ministry of Truth]</color> Petition failed. Darkness proceeds as scheduled—Ministry of Plenty has authorized 5x night quotas.",
                ["SkippedV2"] = "<color=#7EC8E3>[Ministry of Truth]</color> Approved. Records confirm it has always been {0:00}:{1:00}; tonight never happened.",
                ["NoVote"] = "<color=#7EC8E3>[Ministry of Truth]</color> No active celestial revision right now.",
                ["AlreadyVoted"] = "<color=#7EC8E3>[Ministry of Truth]</color> Your signature is already on file. No need to pledge loyalty twice.",
                ["StatusV2"] = "<color=#7EC8E3>[Ministry of Truth]</color> Revision votes: {0}/{1}. Type /vt to sign.",
                ["UsageV2"] = "Usage: /vt (vote) or /vt status."
            };
            var zh = new Dictionary<string, string>
            {
                ["OpenV2"] = "<color=#7EC8E3>[真理部]</color> 检测到天色企图变暗。输入 /vt 联名更正天体运行，集齐 {0} 票即抹除黑夜并取消今晚 5 倍夜班。",
                ["Count"] = "<color=#7EC8E3>[真理部]</color> 联名更正进度：{0}/{1}。",
                ["Failed"] = "<color=#7EC8E3>[真理部]</color> 联名未凑齐，今夜按计划维持天黑——富裕部已为留守矿工开放 5 倍配额。",
                ["SkippedV2"] = "<color=#7EC8E3>[真理部]</color> 联名通过：经档案核实，此刻一直都是 {0:00}:{1:00}，黑夜从未发生过。",
                ["NoVote"] = "<color=#7EC8E3>[真理部]</color> 当前没有进行中的天体更正联名。",
                ["AlreadyVoted"] = "<color=#7EC8E3>[真理部]</color> 你的联名已归档，请勿重复表忠。",
                ["StatusV2"] = "<color=#7EC8E3>[真理部]</color> 联名进度：{0}/{1}，输入 /vt 参与更正。",
                ["UsageV2"] = "用法：/vt 投票跳夜，/vt status 查票数。"
            };

            var ru = new Dictionary<string, string>
            {
                ["OpenV2"] = "<color=#7EC8E3>[Министерство правды]</color> Зафиксирован несанкционированный закат. Введите /vt, чтобы подать петицию о правке небесной механики и стереть эту ночь вместе с ночной сменой ×5. Требуется голосов: {0}.",
                ["Count"] = "<color=#7EC8E3>[Министерство правды]</color> Собрано подписей за отмену ночи: {0}/{1}.",
                ["Failed"] = "<color=#7EC8E3>[Министерство правды]</color> Подписей не хватило. Темнота наступает по плану. Министерство изобилия утвердило ночную норму добычи ×5.",
                ["SkippedV2"] = "<color=#7EC8E3>[Министерство правды]</color> Утверждено. Согласно архивам, на часах всегда было {0:00}:{1:00}. Этой ночи никогда не существовало.",
                ["NoVote"] = "<color=#7EC8E3>[Министерство правды]</color> Сбор подписей за отмену ночи сейчас не ведётся.",
                ["AlreadyVoted"] = "<color=#7EC8E3>[Министерство правды]</color> Ваша подпись уже подшита в дело. Повторно доказывать преданность не требуется.",
                ["StatusV2"] = "<color=#7EC8E3>[Министерство правды]</color> За отмену ночи: {0}/{1}. Введите /vt, чтобы поставить подпись.",
                ["UsageV2"] = "/vt — проголосовать за пропуск ночи, /vt status — узнать число голосов."
            };

            lang.RegisterMessages(en, this, "en");
            lang.RegisterMessages(zh, this, "zh");
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(ru, this, "ru");
        }

        private void OnServerInitialized()
        {
            if (TOD_Sky.Instance == null || TOD_Sky.Instance.Components?.Time == null)
            {
                PrintError("TOD sky is unavailable; Night Vote has not started.");
                return;
            }

            TOD_Sky.Instance.Components.Time.OnSunset += AtSunset;
            skySubscribed = true;
            checkTimer = timer.Every(5f, CheckTime);
            CheckTime();
        }

        private void Unload()
        {
            checkTimer?.Destroy();
            checkTimer = null;

            if (skySubscribed && TOD_Sky.Instance?.Components?.Time != null)
            {
                TOD_Sky.Instance.Components.Time.OnSunset -= AtSunset;
                skySubscribed = false;
            }

            CloseVote();
        }

        private void CheckTime()
        {
            if (!settings.Enabled)
            {
                return;
            }

            TOD_Sky sky = TOD_Sky.Instance;
            if (sky == null || sky.Cycle == null)
            {
                return;
            }

            if (voteOpen)
            {
                if (sky.IsNight)
                {
                    AtSunset();
                }
                return;
            }

            if (sky.IsNight)
            {
                return;
            }

            DateTime day = sky.Cycle.DateTime.Date;
            if (day == voteDate)
            {
                return;
            }

            float hour = sky.Cycle.Hour;
            float openingHour = sky.SunsetTime - settings.LeadGameMinutes / 60f;
            if (hour < openingHour || hour >= sky.SunsetTime || OnlineCount() == 0)
            {
                return;
            }

            voteDate = day;
            voteOpen = true;
            voteGeneration++;
            yesVotes.Clear();
            Announce("OpenV2", RequiredVotes());
        }

        [ChatCommand("vt")]
        private void VoteShort(BasePlayer player, string command, string[] args) => VoteDay(player, command, args);

        [ChatCommand("voteday")]
        private void VoteDay(BasePlayer player, string command, string[] args)
        {
            if (player == null || !player.IsConnected || player.IsNpc)
            {
                return;
            }

            if (args != null && args.Length == 1 && args[0].Equals("status", StringComparison.OrdinalIgnoreCase))
            {
                Say(player, voteOpen ? "StatusV2" : "NoVote", yesVotes.Count, RequiredVotes());
                return;
            }

            if (args != null && args.Length > 0)
            {
                Say(player, "UsageV2");
                return;
            }

            if (!voteOpen)
            {
                Say(player, "NoVote");
                return;
            }

            if (!yesVotes.Add(player.userID))
            {
                Say(player, "AlreadyVoted");
                return;
            }

            CheckMajority();
            ScheduleCount();
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || !voteOpen)
            {
                return;
            }

            timer.Once(2f, () =>
            {
                if (player != null && player.IsConnected && !player.IsNpc && voteOpen)
                {
                    Say(player, "OpenV2", RequiredVotes());
                }
            });
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null || !voteOpen)
            {
                return;
            }

            yesVotes.Remove(player.userID);
            ScheduleCount();
        }

        private void ScheduleCount()
        {
            if (!voteOpen || countTimer != null)
            {
                return;
            }

            int generation = voteGeneration;
            countTimer = timer.Once(0.1f, () =>
            {
                countTimer = null;
                if (generation != voteGeneration || !voteOpen)
                {
                    return;
                }

                CheckMajority();
                if (voteOpen)
                {
                    Announce("Count", yesVotes.Count, RequiredVotes());
                }
            });
        }

        private void CloseVote()
        {
            voteOpen = false;
            voteGeneration++;
            yesVotes.Clear();
            countTimer?.Destroy();
            countTimer = null;
        }

        private void CheckMajority()
        {
            if (!voteOpen || yesVotes.Count < RequiredVotes())
            {
                return;
            }

            TOD_Sky sky = TOD_Sky.Instance;
            if (sky == null || sky.Cycle == null)
            {
                return;
            }

            // Close before advancing time so any synchronous sunset callback cannot fail this vote.
            CloseVote();
            sky.Cycle.DateTime = sky.Cycle.DateTime.Date.AddDays(1).AddHours(settings.MorningHour);
            DateTime morning = sky.Cycle.DateTime;
            Announce("SkippedV2", morning.Hour, morning.Minute);
            Puts("Vote passed; immediately advanced game date to next morning.");
        }

        private void AtSunset()
        {
            if (!voteOpen)
            {
                return;
            }

            CloseVote();
            Announce("Failed");
        }

        [ConsoleCommand("nightvote.status")]
        private void StatusCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null)
            {
                return;
            }

            TOD_Sky sky = TOD_Sky.Instance;
            arg.ReplyWith(
                $"enabled={settings.Enabled} open={voteOpen} votes={yesVotes.Count} required={RequiredVotes()} " +
                $"leadMinutes={settings.LeadGameMinutes} morning={settings.MorningHour:0.00} " +
                $"hour={(sky == null ? -1f : sky.Cycle.Hour):0.00} sunset={(sky == null ? -1f : sky.SunsetTime):0.00}");
        }

        private static int OnlineCount()
        {
            int count = 0;
            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                if (player != null && player.IsConnected && !player.IsNpc)
                {
                    count++;
                }
            }
            return count;
        }

        private static int RequiredVotes() => Math.Max(1, (OnlineCount() + 1) / 2);

        private void Say(BasePlayer player, string key, params object[] args)
        {
            string code = lang.GetLanguage(player.UserIDString) ?? "en";
            string message = lang.GetMessageByLanguage(key, this,
                code.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : code);
            SendReply(player, args == null || args.Length == 0
                ? message
                : string.Format(CultureInfo.InvariantCulture, message, args));
        }

        private void Announce(string key, params object[] args)
        {
            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                if (player != null && player.IsConnected && !player.IsNpc)
                {
                    Say(player, key, args);
                }
            }
        }
    }
}
