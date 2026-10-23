using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Oxide.Plugins
{
    [Info("Night Vote", "OWALabuy", "0.2.2")]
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
        private bool countScheduled;
        private int voteGeneration;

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
            announcementsStopped = false;
            eligiblePlayers.Clear(); eligibleOrder.Clear();
            foreach (var player in BasePlayer.activePlayerList) IndexEligiblePlayer(player);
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
            announcementsStopped = true;
            if (skySubscribed && TOD_Sky.Instance?.Components?.Time != null)
                TOD_Sky.Instance.Components.Time.OnSunset -= AtSunset;
            CloseVote(); eligiblePlayers.Clear(); eligibleOrder.Clear();
        }

        private void CheckTime()
        {
            if (!settings.Enabled || announcementsStopped) return;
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
            voteOpen = true; voteGeneration++; countScheduled = false;
            yesVotes.Clear();
            Announce("OpenV2", RequiredVotes());
        }

        [ChatCommand("vt")]
        private void VoteShort(BasePlayer player, string command, string[] args) => VoteDay(player, command, args);

        [ChatCommand("voteday")]
        private void VoteDay(BasePlayer player, string command, string[] args)
        {
            if (player == null || !player.IsConnected || player.IsNpc) return;
            if (args != null && args.Length == 1 && args[0].Equals("status", StringComparison.OrdinalIgnoreCase))
            {
                Say(player, voteOpen ? "StatusV2" : "NoVote",
                    yesVotes.Count, RequiredVotes());
                return;
            }
            if (args != null && args.Length > 0) { Say(player, "UsageV2"); return; }
            if (!voteOpen) { Say(player, "NoVote"); return; }
            if (!yesVotes.Add(player.userID)) { Say(player, "AlreadyVoted"); return; }

            CheckMajority();
            ScheduleCount();
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null || !RemoveEligiblePlayer(player)) return;
            if (!voteOpen) return;
            yesVotes.Remove(player.userID);
            // Recount after the disconnect is removed from activePlayerList.
            ScheduleCount();
        }

        private void ScheduleCount()
        {
            if (!voteOpen || countScheduled) return;
            countScheduled = true; int generation = voteGeneration;
            timer.Once(0.1f, () =>
            {
                if (generation != voteGeneration) return;
                countScheduled = false;
                if (!voteOpen) return;
                CheckMajority();
                if (voteOpen) Announce("Count", yesVotes.Count, RequiredVotes());
            });
        }

        private void CloseVote()
        { voteOpen = false; countScheduled = false; voteGeneration++; yesVotes.Clear(); CancelAnnouncements(); }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || announcementsStopped) return;
            IndexEligiblePlayer(player);
            timer.Once(2f, () =>
            {
                if (player == null || !player.IsConnected || !voteOpen) return;
                Say(player, "OpenV2", RequiredVotes());
            });
        }

        private void CheckMajority()
        {
            if (!voteOpen || yesVotes.Count < RequiredVotes()) return;
            var sky = TOD_Sky.Instance;
            if (sky == null || sky.Cycle == null) return;
            // Close before changing time: a synchronous sunset callback must not fail this vote.
            CloseVote();
            sky.Cycle.DateTime = sky.Cycle.DateTime.Date.AddDays(1).AddHours(settings.MorningHour);
            Announce("SkippedV2", settings.MorningHour);
            Puts("Vote passed; immediately advanced game date to next morning.");
        }

        private void AtSunset()
        {
            if (!voteOpen) return;
            CloseVote();
            Announce("Failed");
        }

        [ConsoleCommand("nightvote.status")]
        private void StatusCommand(ConsoleSystem.Arg arg)
        {
            // Server console/RCON only; no player information is returned.
            if (arg.Connection != null) return;
            var sky = TOD_Sky.Instance;
            arg.ReplyWith($"enabled={settings.Enabled} open={voteOpen} votes={yesVotes.Count} required={RequiredVotes()} " +
                $"leadMinutes={settings.LeadGameMinutes} morning={settings.MorningHour:0.00} hour={(sky == null ? -1f : sky.Cycle.Hour):0.00} sunset={(sky == null ? -1f : sky.SunsetTime):0.00}");
        }

        private int OnlineCount() => eligiblePlayers.Count;

        private int RequiredVotes() => Math.Max(1, (OnlineCount() + 1) / 2);

        private string Message(string key, BasePlayer player) => lang.GetMessage(key, this, player.UserIDString);

        private void Say(BasePlayer player, string key, params object[] args) =>
            SendReply(player, string.Format(Message(key, player), args));

        // BEGIN NIGHT VOTE AUDIENCE
        private sealed class Voter
        {
            public BasePlayer Player; public LinkedListNode<Voter> Node; public long LastMessage;
        }
        private readonly Dictionary<ulong, Voter> eligiblePlayers = new Dictionary<ulong, Voter>();
        private readonly LinkedList<Voter> eligibleOrder = new LinkedList<Voter>();
        private void IndexEligiblePlayer(BasePlayer player)
        {
            if (player == null || !player.IsConnected || player.IsNpc) return;
            if (eligiblePlayers.TryGetValue(player.userID, out var existing)) { existing.Player = player; return; }
            var voter = new Voter { Player = player }; voter.Node = eligibleOrder.AddLast(voter); eligiblePlayers.Add(player.userID, voter);
        }
        private bool RemoveEligiblePlayer(BasePlayer player)
        {
            if (!eligiblePlayers.TryGetValue(player.userID, out var voter) || !ReferenceEquals(voter.Player, player)) return false;
            eligiblePlayers.Remove(player.userID); eligibleOrder.Remove(voter.Node); return true;
        }
        private sealed class Announcement
        {
            public string Key; public object[] Arguments; public int Generation, Remaining; public long Id;
        }
        // At most opening + latest count. Terminal transitions retire both before adding one result.
        private readonly Queue<Announcement> announcements = new Queue<Announcement>();
        private Announcement countAnnouncement;
        private bool announcementScheduled, announcementsStopped;
        private int announcementTicket, announcementFrame = -1;
        private long announcementId;
        private void CancelAnnouncements()
        {
            announcements.Clear(); countAnnouncement = null; announcementScheduled = false; announcementTicket++;
        }
        private void Announce(string key, params object[] args)
        {
            if (announcementsStopped || eligiblePlayers.Count == 0) return;
            if (key == "Count" && countAnnouncement != null)
            { countAnnouncement.Arguments = args; countAnnouncement.Remaining = eligiblePlayers.Count; countAnnouncement.Id = ++announcementId; return; }
            if (announcements.Count >= 2) CancelAnnouncements();
            var work = new Announcement { Key = key, Arguments = args, Generation = voteGeneration, Remaining = eligiblePlayers.Count, Id = ++announcementId };
            announcements.Enqueue(work); if (key == "Count") countAnnouncement = work;
            ScheduleAnnouncements();
        }
        private void ScheduleAnnouncements()
        {
            if (announcementsStopped || announcementScheduled || announcements.Count == 0) return;
            announcementScheduled = true; int ticket = ++announcementTicket;
            timer.Once(.02f, () => ContinueAnnouncements(ticket));
        }
        private void ContinueAnnouncements(int ticket)
        {
            if (!announcementScheduled || ticket != announcementTicket || announcementsStopped) return;
            announcementScheduled = false;
            if (announcementFrame == UnityEngine.Time.frameCount) { ScheduleAnnouncements(); return; }
            announcementFrame = UnityEngine.Time.frameCount;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int visited = 0; visited < 16 && announcements.Count > 0 && (visited == 0 || clock.Elapsed.TotalMilliseconds < 1d); visited++)
            {
                var work = announcements.Peek();
                if (work.Generation != voteGeneration || work.Remaining == 0 || eligibleOrder.Count == 0)
                { announcements.Dequeue(); if (ReferenceEquals(work, countAnnouncement)) countAnnouncement = null; continue; }
                var voter = eligibleOrder.First.Value; eligibleOrder.Remove(voter.Node); eligibleOrder.AddLast(voter.Node); work.Remaining--;
                if (voter.LastMessage == work.Id) continue;
                voter.LastMessage = work.Id; var player = voter.Player;
                if (player != null && player.IsConnected && !player.IsNpc) Say(player, work.Key, work.Arguments);
            }
            ScheduleAnnouncements();
        }
        // END NIGHT VOTE AUDIENCE

        private void RegisterLanguage()
        {
            var en = new Dictionary<string, string>
            {
                ["OpenV2"] = "Evening is approaching. Type /vt to skip night. At least half of online players must agree ({0} votes now); passing immediately advances to the next morning and skips night gathering bonuses.",
                ["Count"] = "Skip night votes: {0}/{1} required.",
                ["Failed"] = "Skip night vote did not pass. Night will continue normally.",
                ["SkippedV2"] = "Vote passed; advanced immediately to {0:00}:00 the next morning.",
                ["NoVote"] = "There is no active night vote.",
                ["AlreadyVoted"] = "You have already voted yes.",
                ["StatusV2"] = "Skip night votes: {0}/{1} required. Type /vt to vote yes.",
                ["UsageV2"] = "Use /vt to vote yes, or /vt status to check."
            };
            var zh = new Dictionary<string, string>
            {
                ["OpenV2"] = "傍晚将至，输入 /vt 投票跳夜；在线玩家至少一半赞成即通过（目前需 {0} 票）。通过后立即到次日早晨，也会跳过今晚的夜采加成时段。",
                ["Count"] = "跳夜赞成票：{0}/{1}。",
                ["Failed"] = "跳夜投票未通过，今晚照常进行。",
                ["SkippedV2"] = "投票已通过，立即切到次日 {0:00}:00。",
                ["NoVote"] = "当前没有进行中的跳夜投票。",
                ["AlreadyVoted"] = "你已经投过赞成票。",
                ["StatusV2"] = "跳夜赞成票：{0}/{1}。输入 /vt 投赞成票。",
                ["UsageV2"] = "输入 /vt 投赞成票，或 /vt status 查看进度。"
            };
            lang.RegisterMessages(en, this, "en");
            lang.RegisterMessages(zh, this, "zh");
            lang.RegisterMessages(zh, this, "zh-CN");
        }
    }
}
