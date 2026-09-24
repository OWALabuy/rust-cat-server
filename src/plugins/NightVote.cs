using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Oxide.Plugins
{
    [Info("Night Vote", "OWALabuy", "0.1.0")]
    [Description("Vote before sunset to advance to the following morning at sunset.")]
    public class NightVote : RustPlugin
    {
        private sealed class VoteConfig
        {
            [JsonProperty("Enabled")]
            public bool Enabled = true;

            [JsonProperty("Open this many in-game minutes before sunset")]
            public int LeadGameMinutes = 60;

            [JsonProperty("Next morning hour (0-12)")]
            public float MorningHour = 7f;
        }

        private VoteConfig settings;
        private readonly HashSet<ulong> yesVotes = new HashSet<ulong>();
        private DateTime voteDate = DateTime.MinValue;
        private bool voteOpen;
        private bool approved;
        private bool skySubscribed;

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
                    throw new Exception("LeadGameMinutes must be 1-180 and MorningHour must be 0-12.");
            }
            catch (Exception e)
            {
                PrintError("Invalid NightVote config: " + e.Message);
                settings = new VoteConfig { Enabled = false };
            }
        }

        protected override void SaveConfig() => Config.WriteObject(settings, true);

        private void Init()
        {
            RegisterLanguage();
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
            timer.Every(5f, CheckTime);
            CheckTime();
        }

        private void Unload()
        {
            if (skySubscribed && TOD_Sky.Instance?.Components?.Time != null)
                TOD_Sky.Instance.Components.Time.OnSunset -= AtSunset;
            yesVotes.Clear();
            voteOpen = false;
            approved = false;
        }

        private void CheckTime()
        {
            if (!settings.Enabled) return;
            var sky = TOD_Sky.Instance;
            if (sky == null || sky.Cycle == null) return;

            if (voteOpen)
            {
                // Also close on a night transition if another time plugin bypasses OnSunset.
                if (sky.IsNight) AtSunset();
                return;
            }

            if (sky.IsNight) return;
            DateTime day = sky.Cycle.DateTime.Date;
            if (day == voteDate) return;

            float hour = sky.Cycle.Hour;
            float openingHour = sky.SunsetTime - settings.LeadGameMinutes / 60f;
            if (hour < openingHour || hour >= sky.SunsetTime) return;
            if (OnlineCount() == 0) return;

            voteDate = day;
            voteOpen = true;
            approved = false;
            yesVotes.Clear();
            Announce("Open", RequiredVotes());
        }

        [ChatCommand("voteday")]
        private void VoteDay(BasePlayer player, string command, string[] args)
        {
            if (player == null || !player.IsConnected || player.IsNpc) return;
            if (args != null && args.Length == 1 && args[0].Equals("status", StringComparison.OrdinalIgnoreCase))
            {
                Say(player, voteOpen ? (approved ? "ApprovedStatus" : "Status") : "NoVote",
                    yesVotes.Count, RequiredVotes());
                return;
            }
            if (args != null && args.Length > 0) { Say(player, "Usage"); return; }
            if (!voteOpen) { Say(player, "NoVote"); return; }
            if (approved) { Say(player, "AlreadyApproved"); return; }
            if (!yesVotes.Add(player.userID)) { Say(player, "AlreadyVoted"); return; }

            int needed = RequiredVotes();
            Announce("Count", yesVotes.Count, needed);
            CheckMajority();
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null || !voteOpen || approved) return;
            yesVotes.Remove(player.userID);
            // Recount after the disconnect is removed from activePlayerList.
            timer.Once(0.1f, () =>
            {
                if (!voteOpen || approved) return;
                Announce("Count", yesVotes.Count, RequiredVotes());
                CheckMajority();
            });
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null) return;
            timer.Once(2f, () =>
            {
                if (player == null || !player.IsConnected || !voteOpen) return;
                if (approved) Say(player, "AlreadyApproved");
                else Say(player, "Open", RequiredVotes());
            });
        }

        private void CheckMajority()
        {
            if (!voteOpen || approved || yesVotes.Count < RequiredVotes()) return;
            approved = true;
            Announce("Approved");
        }

        private void AtSunset()
        {
            if (!voteOpen) return;
            voteOpen = false;
            yesVotes.Clear();
            if (!approved)
            {
                Announce("Failed");
                return;
            }

            approved = false;
            var sky = TOD_Sky.Instance;
            if (sky == null || sky.Cycle == null) return;
            DateTime nextMorning = sky.Cycle.DateTime.Date.AddDays(1).AddHours(settings.MorningHour);
            sky.Cycle.DateTime = nextMorning;
            Announce("Skipped");
            Puts("Vote passed; advanced game date to next morning at sunset.");
        }

        [ConsoleCommand("nightvote.status")]
        private void StatusCommand(ConsoleSystem.Arg arg)
        {
            // Server console/RCON only; no player information is returned.
            if (arg.Connection != null) return;
            var sky = TOD_Sky.Instance;
            arg.ReplyWith($"enabled={settings.Enabled} open={voteOpen} approved={approved} votes={yesVotes.Count} required={RequiredVotes()} " +
                $"hour={(sky == null ? -1f : sky.Cycle.Hour):0.00} sunset={(sky == null ? -1f : sky.SunsetTime):0.00}");
        }

        private int OnlineCount()
        {
            int count = 0;
            foreach (var player in BasePlayer.activePlayerList)
                if (player != null && player.IsConnected && !player.IsNpc) count++;
            return count;
        }

        private int RequiredVotes() => OnlineCount() / 2 + 1;

        private string Message(string key, BasePlayer player) => lang.GetMessage(key, this, player.UserIDString);

        private void Say(BasePlayer player, string key, params object[] args) =>
            SendReply(player, string.Format(Message(key, player), args));

        private void Announce(string key, params object[] args)
        {
            foreach (var player in BasePlayer.activePlayerList)
                if (player != null && player.IsConnected && !player.IsNpc) Say(player, key, args);
        }

        private void RegisterLanguage()
        {
            var en = new Dictionary<string, string>
            {
                ["Open"] = "Night is approaching. Type /voteday to vote for skipping it. More than half of online players must agree ({0} votes now). If it passes, time will advance to the next morning at sunset.",
                ["Count"] = "Skip night votes: {0}/{1} required.",
                ["Approved"] = "Skip night vote passed. Time will advance to the next morning when night begins.",
                ["Failed"] = "Skip night vote did not pass. Night will continue normally.",
                ["Skipped"] = "Night has arrived. The vote passed; it is now the next morning.",
                ["NoVote"] = "There is no active night vote.",
                ["AlreadyVoted"] = "You have already voted yes.",
                ["AlreadyApproved"] = "The vote has passed; waiting for sunset.",
                ["Status"] = "Skip night votes: {0}/{1} required. Type /voteday to vote yes.",
                ["ApprovedStatus"] = "The vote passed with {0} yes votes; waiting for sunset.",
                ["Usage"] = "Use /voteday to vote yes, or /voteday status to check."
            };
            var zh = new Dictionary<string, string>
            {
                ["Open"] = "夜晚快到了。输入 /voteday 投赞成票；须超过当前在线玩家的一半（目前需 {0} 票）。通过后会在夜晚到来时跳到次日早晨。",
                ["Count"] = "跳夜赞成票：{0}/{1}。",
                ["Approved"] = "跳夜投票已通过；夜晚到来时才会切到次日早晨。",
                ["Failed"] = "跳夜投票未通过，今晚照常进行。",
                ["Skipped"] = "夜晚已到，按投票结果切到了次日早晨。",
                ["NoVote"] = "当前没有进行中的跳夜投票。",
                ["AlreadyVoted"] = "你已经投过赞成票。",
                ["AlreadyApproved"] = "投票已通过，正在等待夜晚到来。",
                ["Status"] = "跳夜赞成票：{0}/{1}。输入 /voteday 投赞成票。",
                ["ApprovedStatus"] = "已有 {0} 票通过跳夜，正在等待夜晚到来。",
                ["Usage"] = "输入 /voteday 投赞成票，或 /voteday status 查看进度。"
            };
            lang.RegisterMessages(en, this, "en");
            lang.RegisterMessages(zh, this, "zh");
            lang.RegisterMessages(zh, this, "zh-CN");
        }
    }
}
