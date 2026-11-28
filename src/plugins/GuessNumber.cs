using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Libraries.Covalence;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Guess Number", "OWALabuy", "0.2.1")]
    [Description("Timed public-chat number game with a weighted item prize pool.")]
    public class GuessNumber : RustPlugin
    {
        [PluginReference] private Plugin BetterChat;

        private sealed class Prize
        {
            [JsonProperty("Item shortname")] public string Shortname;
            [JsonProperty("Amount")] public int Amount;
            [JsonProperty("Weight out of 1000")] public int Weight;
            [JsonProperty("Chinese name")] public string NameZh;
            [JsonProperty("English name")] public string NameEn;
        }

        private sealed class Settings
        {
            [JsonProperty("Enabled")] public bool Enabled = true;
            [JsonProperty("Minutes between rounds after a round ends")] public float IntervalMinutes = 60f;
            [JsonProperty("Seconds without a valid guess before a round ends")] public float InactivitySeconds = 300f;
            [JsonProperty("Seconds between valid guesses from one player")] public float PlayerCooldownSeconds = 5f;
            [JsonProperty("Prize pool")] public List<Prize> Prizes;
        }

        private sealed class Claim
        {
            public long Id;
            public ulong PlayerId;
            public string Shortname;
            public int Amount;
            // Pending is claimable. Delivering requires console review after an interruption.
            // Paid must be retained so an interrupted write cannot reopen an older claim.
            public string State;
        }

        private sealed class SavedData
        {
            public string Epoch;
            public long Sequence;
            public long NextClaimId = 1;
            public List<Claim> Claims = new List<Claim>();
        }

        private Settings settings;
        private SavedData data;
        private bool ready, claimStorageFailed, collectionScheduled;
        private const int MaximumCollections = 256, MaximumQueuedClaims = 4096;
        private int queuedClaims;
        private sealed class ClaimCollection { public ulong PlayerId; public BasePlayer Player; public readonly Queue<Claim> Claims = new Queue<Claim>(); public readonly HashSet<long> Seen = new HashSet<long>(); }
        private readonly Queue<ClaimCollection> collections = new Queue<ClaimCollection>();
        private readonly Dictionary<ulong, ClaimCollection> collecting = new Dictionary<ulong, ClaimCollection>();
        private RecordJournal claimJournal;
        private readonly Dictionary<long, Claim> claimsById = new Dictionary<long, Claim>(), openClaims = new Dictionary<long, Claim>();
        private readonly Dictionary<long, int> claimPositions = new Dictionary<long, int>();
        private readonly Dictionary<ulong, SortedDictionary<long, Claim>> claimsByPlayer = new Dictionary<ulong, SortedDictionary<long, Claim>>();
        private bool roundOpen;
        private int answer;
        private DateTime nextRoundUtc;
        private DateTime lastValidGuessUtc;
        private readonly Dictionary<ulong, DateTime> lastGuessByPlayer = new Dictionary<ulong, DateTime>();

        private static List<Prize> DefaultPrizes() => new List<Prize>
        {
            new Prize { Shortname = "cloth", Amount = 300, Weight = 100, NameZh = "布", NameEn = "cloth" },
            new Prize { Shortname = "lowgradefuel", Amount = 200, Weight = 100, NameZh = "低级燃料", NameEn = "low grade fuel" },
            new Prize { Shortname = "metal.fragments", Amount = 1500, Weight = 100, NameZh = "金属碎片", NameEn = "metal fragments" },
            new Prize { Shortname = "ammo.rifle", Amount = 120, Weight = 80, NameZh = "5.56 子弹", NameEn = "5.56 ammo" },
            new Prize { Shortname = "syringe.medical", Amount = 20, Weight = 120, NameZh = "医疗针", NameEn = "medical syringes" },
            new Prize { Shortname = "largemedkit", Amount = 10, Weight = 80, NameZh = "大医疗箱", NameEn = "large medkits" },
            new Prize { Shortname = "scrap", Amount = 500, Weight = 100, NameZh = "废料", NameEn = "scrap" },
            new Prize { Shortname = "metal.refined", Amount = 200, Weight = 70, NameZh = "高品质金属", NameEn = "high quality metal" },
            new Prize { Shortname = "ammo.rocket.basic", Amount = 3, Weight = 50, NameZh = "普通火箭弹", NameEn = "rockets" },
            new Prize { Shortname = "ammo.rocket.hv", Amount = 7, Weight = 50, NameZh = "高速火箭弹", NameEn = "high velocity rockets" },
            new Prize { Shortname = "explosive.timed", Amount = 2, Weight = 30, NameZh = "C4", NameEn = "timed explosives" },
            new Prize { Shortname = "rocket.launcher", Amount = 1, Weight = 40, NameZh = "火箭发射器", NameEn = "rocket launcher" },
            new Prize { Shortname = "rifle.ak", Amount = 1, Weight = 75, NameZh = "AK", NameEn = "AK" },
            new Prize { Shortname = "largebackpack", Amount = 1, Weight = 5, NameZh = "大背包", NameEn = "large backpack" }
        };

        protected override void LoadDefaultConfig()
        {
            settings = new Settings { Prizes = DefaultPrizes() };
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<Settings>() ?? new Settings();
                if (settings.IntervalMinutes < 1f || settings.IntervalMinutes > 1440f ||
                    settings.InactivitySeconds < 10f || settings.InactivitySeconds > 3600f ||
                    settings.PlayerCooldownSeconds < 1f || settings.PlayerCooldownSeconds > 60f ||
                    settings.Prizes == null || settings.Prizes.Count == 0)
                    throw new Exception("Invalid timing or an empty prize pool.");
                int total = 0;
                foreach (var prize in settings.Prizes)
                {
                    if (prize == null || string.IsNullOrWhiteSpace(prize.Shortname) || prize.Amount < 1 || prize.Amount > 100000 ||
                        prize.Weight < 1 || string.IsNullOrWhiteSpace(prize.NameZh) || string.IsNullOrWhiteSpace(prize.NameEn))
                        throw new Exception("Every prize needs an item, amount, weight and names.");
                    total += prize.Weight;
                }
                if (total != 1000) throw new Exception("Prize weights must total 1000.");
            }
            catch (Exception e)
            {
                PrintError("Invalid GuessNumber config; activity disabled: " + e.Message);
                settings = new Settings { Enabled = false, Prizes = DefaultPrizes() };
            }
        }

        protected override void SaveConfig() => Config.WriteObject(settings, true);

        private void Init()
        {
            RegisterMessages();
            try
            {
                string path = Path.Combine(Interface.Oxide.DataDirectory, Name + ".json");
                data = File.Exists(path) ? JsonConvert.DeserializeObject<SavedData>(File.ReadAllText(path)) : new SavedData();
                ValidateClaims(); RebuildClaimIndexes();
                string journalPath = Path.Combine(Interface.Oxide.DataDirectory, Name + ".journal");
                if (string.IsNullOrEmpty(data.Epoch))
                {
                    if (File.Exists(journalPath) && new FileInfo(journalPath).Length > 0) throw new Exception("Unbound claim journal; preserve original files.");
                    data.Epoch = Guid.NewGuid().ToString("N"); WriteClaimSnapshot(0);
                }
                if (!Guid.TryParseExact(data.Epoch, "N", out _)) throw new Exception("Invalid claim epoch.");
                claimJournal = new RecordJournal(journalPath, data.Epoch, data.Sequence, ReplayClaimRecord);
                ValidateClaims(); RebuildClaimIndexes();
                claimJournal.Checkpoint(WriteClaimSnapshot);
            }
            catch (Exception e)
            {
                claimStorageFailed = true; data = null;
                PrintError("Unable to read claims; activity disabled to protect rewards: " + e);
            }
        }

        private void OnServerInitialized()
        {
            if (data == null || !settings.Enabled) return;
            foreach (var prize in settings.Prizes)
            {
                if (ItemManager.FindItemDefinition(prize.Shortname) != null) continue;
                PrintError("Unknown prize item " + prize.Shortname + "; activity disabled.");
                return;
            }
            ready = true;
            nextRoundUtc = DateTime.UtcNow.AddMinutes(settings.IntervalMinutes);
            timer.Every(1f, Tick);
            int reviewCount = 0;
            foreach (var claim in openClaims.Values)
                if (claim.State == "delivering") reviewCount++;
            if (reviewCount > 0) PrintWarning(reviewCount + " interrupted claim(s) require guessnumber.claims and guessnumber.resolve.");
        }

        private void Unload()
        {
            if (roundOpen) Announce("Cancelled");
            ready = false; roundOpen = false;
            ClearCollections();
            SaveData();
        }

        private void OnServerSave() { if (claimJournal != null && claimJournal.Bytes >= 4L * 1024 * 1024) SaveData(); }

        private void Tick()
        {
            if (!ready || !settings.Enabled) return;
            var now = DateTime.UtcNow;
            if (roundOpen)
            {
                if (BetterChat == null) { EndRound("Cancelled"); return; }
                if ((now - lastValidGuessUtc).TotalSeconds >= settings.InactivitySeconds)
                    EndRound("TimedOut");
                return;
            }
            if (now < nextRoundUtc || BetterChat == null) return;
            if (OnlineCount() == 0) { nextRoundUtc = now.AddMinutes(1); return; }
            roundOpen = true;
            answer = UnityEngine.Random.Range(1, 6);
            lastValidGuessUtc = now;
            lastGuessByPlayer.Clear();
            Announce("Open", settings.PlayerCooldownSeconds, settings.InactivitySeconds / 60f);
        }

        // Better Chat calls this hook before it displays public chat, so rejected guesses
        // can be hidden while unrelated chat remains untouched.
        private object OnBetterChat(Dictionary<string, object> messageData)
        {
            if (!ready || claimStorageFailed || !roundOpen || messageData == null ||
                !messageData.TryGetValue("ChatChannel", out var channel) || channel.ToString() != "Global" ||
                !messageData.TryGetValue("Player", out var author) || !(author is IPlayer iPlayer) ||
                !(iPlayer.Object is BasePlayer player) || !player.IsConnected || player.IsNpc ||
                !messageData.TryGetValue("Message", out var raw) || !(raw is string message)) return null;

            message = message.Trim();
            if (message.Length != 1 || message[0] < '1' || message[0] > '5') return null;
            var now = DateTime.UtcNow;
            if (lastGuessByPlayer.TryGetValue(player.userID, out var last) &&
                (now - last).TotalSeconds < settings.PlayerCooldownSeconds)
            {
                Say(player, "TooSoon", Math.Ceiling(settings.PlayerCooldownSeconds - (now - last).TotalSeconds));
                if (messageData.TryGetValue("CancelOption", out var oldOption) && oldOption != null)
                    messageData["CancelOption"] = Enum.ToObject(oldOption.GetType(), 2);
                return messageData;
            }

            lastGuessByPlayer[player.userID] = now;
            lastValidGuessUtc = now;
            if (message[0] - '0' != answer) return null;

            // Close the round before any item creation. Another chat hook cannot pay twice.
            roundOpen = false;
            nextRoundUtc = now.AddMinutes(settings.IntervalMinutes);
            lastGuessByPlayer.Clear();
            var prize = DrawPrize();
            var claim = new Claim
            {
                Id = data.NextClaimId++, PlayerId = player.userID,
                Shortname = prize.Shortname, Amount = prize.Amount, State = "pending"
            };
            data.Claims.Add(claim);
            if (!SaveData(claim))
            {
                ready = false;
                PrintError("Prize claim could not be saved; activity stopped before item delivery.");
                Say(player, "SaveFailed");
                return null;
            }
            AnnounceWinner(player, prize);
            QueueClaims(player, new[] { claim });
            return null;
        }

        private Prize DrawPrize()
        {
            int draw = UnityEngine.Random.Range(0, 1000);
            foreach (var prize in settings.Prizes)
            {
                draw -= prize.Weight;
                if (draw < 0) return prize;
            }
            return settings.Prizes[settings.Prizes.Count - 1];
        }

        private void EndRound(string message)
        {
            roundOpen = false;
            lastGuessByPlayer.Clear();
            nextRoundUtc = DateTime.UtcNow.AddMinutes(settings.IntervalMinutes);
            Announce(message);
        }

        [ChatCommand("guessclaim")]
        private void GuessClaim(BasePlayer player, string command, string[] args)
        {
            if (!ready || claimStorageFailed || player == null || !player.IsConnected || player.IsNpc || data == null || collecting.ContainsKey(player.userID)) return;
            var claims = PlayerClaims(player.userID);
            if (claims.Length == 0) { Say(player, "NoClaim"); return; }
            QueueClaims(player, claims);
        }
        private void QueueClaims(BasePlayer player, IEnumerable<Claim> claims)
        {
            if (queuedClaims >= MaximumQueuedClaims || !collecting.ContainsKey(player.userID) && collecting.Count >= MaximumCollections)
            { Say(player, "ClaimBusy"); return; }
            if (!collecting.TryGetValue(player.userID, out var work))
            {
                work = new ClaimCollection { PlayerId = player.userID, Player = player }; collecting.Add(player.userID, work); collections.Enqueue(work);
            }
            foreach (var claim in claims)
            {
                if (queuedClaims >= MaximumQueuedClaims) { Say(player, "ClaimBusy"); break; }
                if (work.Seen.Add(claim.Id)) { work.Claims.Enqueue(claim); queuedClaims++; }
            }
            ScheduleCollection();
        }
        private void ClearCollections()
        { collections.Clear(); collecting.Clear(); collectionScheduled = false; queuedClaims = 0; }
        private void ScheduleCollection()
        {
            if (collectionScheduled || !ready || claimStorageFailed || collections.Count == 0) return;
            collectionScheduled = true; timer.Once(.02f, ContinueCollection);
        }
        private void ContinueCollection()
        {
            collectionScheduled = false;
            if (!ready || claimStorageFailed || collections.Count == 0) return;
            if (!RewardFrameBudget.TryTake(Time.frameCount)) { ScheduleCollection(); return; }
            var work = collections.Dequeue();
            var player = work.Player;
            var claim = work.Claims.Dequeue(); queuedClaims--;
            if (player != null && player.IsConnected)
            {
                if (claimsById.TryGetValue(claim.Id, out var current) && ReferenceEquals(current, claim))
                {
                    try
                    {
                        if (claim.State == "pending") TryDeliver(player, claim);
                        else if (claim.State == "delivering") Say(player, "NeedsReview");
                    }
                    catch (Exception ex) { PrintError("Claim collection interrupted for " + claim.Id + ": " + ex); }
                }
            }
            if (!ready || claimStorageFailed) { ClearCollections(); return; }
            bool inventoryFull = claim.State == "pending" && player != null && (player.inventory?.containerMain == null ||
                player.inventory.containerMain.capacity <= player.inventory.containerMain.itemList.Count);
            if (player != null && player.IsConnected && work.Claims.Count > 0 && !inventoryFull) collections.Enqueue(work);
            else
            {
                queuedClaims -= work.Claims.Count; work.Claims.Clear();
                collecting.Remove(work.PlayerId);
            }
            ScheduleCollection();
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || data == null || !claimsByPlayer.ContainsKey(player.userID)) return;
            timer.Once(3f, () =>
            {
                if (ready && player != null && player.IsConnected && claimsByPlayer.ContainsKey(player.userID)) Say(player, "ClaimReminder");
            });
        }

        private void TryDeliver(BasePlayer player, Claim claim)
        {
            if (!ready || claimStorageFailed || claim.State != "pending") return;
            var definition = ItemManager.FindItemDefinition(claim.Shortname);
            if (definition == null) { PrintError("Claim " + claim.Id + " has unknown item " + claim.Shortname); return; }
            int stackSize = Math.Max(1, definition.stackable);
            int needed = (int)(((long)claim.Amount + stackSize - 1) / stackSize);
            var main = player.inventory?.containerMain;
            if (main == null || main.capacity - main.itemList.Count < needed)
            {
                Say(player, "InventoryFull", needed);
                return;
            }

            var items = new List<Item>();
            try
            {
                int remaining = claim.Amount;
                while (remaining > 0)
                {
                    int amount = Math.Min(remaining, stackSize);
                    var item = ItemManager.CreateByName(claim.Shortname, amount);
                    if (item == null)
                    {
                        foreach (var created in items) created.Remove();
                        PrintError("Could not create prize item for claim " + claim.Id);
                        return;
                    }
                    items.Add(item);
                    remaining -= amount;
                }

                claim.State = "delivering";
                if (!SaveData(claim))
                {
                    claim.State = "pending";
                    foreach (var item in items) item.Remove();
                    Say(player, "SaveFailed");
                    return;
                }

                int moved = 0;
                foreach (var item in items)
                {
                    if (!item.MoveToContainer(main)) break;
                    moved++;
                }
                for (int i = moved; i < items.Count; i++) items[i].Remove();
                if (moved != items.Count)
                {
                    // Some stacks may already be in the inventory. Never auto-retry an
                    // uncertain payment; console staff can inspect and resolve its ID.
                    if (moved == 0) claim.State = "pending";
                    if (!SaveData(claim)) PrintError("Could not save failed delivery for claim " + claim.Id);
                    if (moved == 0) Say(player, "InventoryFull", needed);
                    else { Say(player, "NeedsReview", claim.Id); PrintError("Partial delivery of claim " + claim.Id); }
                    return;
                }

                claim.State = "paid";
                if (!SaveData(claim)) PrintError("Paid claim " + claim.Id + " was not saved; inspect before resolving after restart.");
                string displayName = definition.displayName.english;
                foreach (var prize in settings.Prizes)
                    if (prize.Shortname == claim.Shortname)
                    {
                        displayName = lang.GetLanguage(player.UserIDString) == "en" ? prize.NameEn : prize.NameZh;
                        break;
                    }
                Say(player, "Delivered", claim.Amount, displayName);
            }
            catch (Exception ex)
            {
                foreach (var item in items) if (item != null && item.parent == null) item.Remove();
                PrintError("Claim " + claim.Id + " delivery interrupted: " + ex);
                if (claim.State == "delivering") Say(player, "NeedsReview");
            }
        }

        [ConsoleCommand("guessnumber.claims")]
        private void ClaimsCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null || data == null) return;
            int count = 0;
            foreach (var claim in openClaims.Values)
            {
                arg.ReplyWith("id=" + claim.Id + " player=" + claim.PlayerId + " item=" + claim.Shortname +
                    " amount=" + claim.Amount + " state=" + claim.State);
                count++;
            }
            if (count == 0) arg.ReplyWith("No outstanding claims.");
        }

        [ConsoleCommand("guessnumber.status")]
        private void StatusCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null) return;
            arg.ReplyWith("enabled=" + settings.Enabled + " ready=" + ready + " open=" + roundOpen +
                " betterchat=" + (BetterChat != null) + " next_utc=" + nextRoundUtc.ToString("o") +
                " outstanding=" + OutstandingCount());
        }

        private int OutstandingCount() { return openClaims.Count; }

        [ConsoleCommand("guessnumber.resolve")]
        private void ResolveCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null || data == null) return;
            if (arg.Args == null || arg.Args.Length != 2 || !long.TryParse(arg.Args[0].ToString(), out var id) ||
                (arg.Args[1].ToString() != "paid" && arg.Args[1].ToString() != "retry"))
            {
                arg.ReplyWith("Usage: guessnumber.resolve <claim-id> paid|retry (inspect inventory first)");
                return;
            }
            if (claimsById.TryGetValue(id, out var claim) && claim.State == "delivering")
            {
                string old = claim.State;
                claim.State = arg.Args[1].ToString() == "paid" ? "paid" : "pending";
                if (!SaveData(claim)) { claim.State = old; arg.ReplyWith("Save failed; unchanged on disk."); return; }
                arg.ReplyWith("Claim " + id + " set to " + claim.State + ".");
                return;
            }
            arg.ReplyWith("No interrupted claim with that ID.");
        }

        private int OnlineCount()
        {
            int count = 0;
            foreach (var player in BasePlayer.activePlayerList)
                if (player != null && player.IsConnected && !player.IsNpc) count++;
            return count;
        }

        private void ValidateClaims()
        {
            if (data == null || data.Claims == null || data.Sequence < 0 || data.NextClaimId < 1 || data.NextClaimId == long.MaxValue) throw new Exception("Invalid claim ledger.");
            foreach (var claim in data.Claims)
                if (claim == null || claim.Id < 1 || claim.Id >= data.NextClaimId || claim.PlayerId == 0 || claim.Amount < 1 || claim.Amount > 100000 ||
                    string.IsNullOrWhiteSpace(claim.Shortname) || claim.State != "pending" && claim.State != "delivering" && claim.State != "paid")
                    throw new Exception("Invalid claim record; preserve original files.");
        }
        private void IndexClaim(Claim claim)
        {
            claimsById[claim.Id] = claim;
            if (claim.State == "paid")
            {
                openClaims.Remove(claim.Id);
                if (claimsByPlayer.TryGetValue(claim.PlayerId, out var player))
                { player.Remove(claim.Id); if (player.Count == 0) claimsByPlayer.Remove(claim.PlayerId); }
            }
            else
            {
                openClaims[claim.Id] = claim;
                if (!claimsByPlayer.TryGetValue(claim.PlayerId, out var player)) claimsByPlayer.Add(claim.PlayerId, player = new SortedDictionary<long, Claim>());
                player[claim.Id] = claim;
            }
        }
        private void RebuildClaimIndexes()
        {
            claimsById.Clear(); openClaims.Clear(); claimsByPlayer.Clear(); claimPositions.Clear();
            for (int i = 0; i < data.Claims.Count; i++)
            {
                var claim = data.Claims[i];
                if (claimsById.ContainsKey(claim.Id)) throw new Exception("Duplicate claim identity.");
                claimPositions.Add(claim.Id, i); IndexClaim(claim);
            }
        }
        private Claim[] PlayerClaims(ulong player)
        { return claimsByPlayer.TryGetValue(player, out var claims) ? claims.Values.Take(MaximumQueuedClaims + 1).ToArray() : Array.Empty<Claim>(); }
        private void ReplayClaimRecord(string key, Newtonsoft.Json.Linq.JToken value)
        {
            if (key == "next") { data.NextClaimId = value.ToObject<long>(); return; }
            var claim = value.ToObject<Claim>();
            if (claim == null || key != "claim:" + claim.Id.ToString(CultureInfo.InvariantCulture)) throw new Exception("Invalid claim journal identity.");
            if (claimPositions.TryGetValue(claim.Id, out int position)) data.Claims[position] = claim;
            else { claimPositions.Add(claim.Id, data.Claims.Count); data.Claims.Add(claim); }
        }
        private void WriteClaimSnapshot(long sequence)
        {
            data.Sequence = sequence;
            string path = Path.Combine(Interface.Oxide.DataDirectory, Name + ".json"), temporary = path + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            byte[] bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(data, Formatting.Indented));
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
            if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
        }
        private bool SaveData(Claim claim = null)
        {
            if (data == null || claimStorageFailed || claimJournal == null) return false;
            try
            {
                if (claim == null) claimJournal.Checkpoint(WriteClaimSnapshot);
                else
                {
                    claimJournal.Append(new Dictionary<string, object> { ["next"] = data.NextClaimId, ["claim:" + claim.Id.ToString(CultureInfo.InvariantCulture)] = claim });
                    IndexClaim(claim);
                }
                return true;
            }
            catch (Exception e) { ready = false; claimStorageFailed = true; ClearCollections(); PrintError("Unable to save GuessNumber data; rewards closed until repaired: " + e); return false; }
        }

        private void AnnounceWinner(BasePlayer winner, Prize prize)
        {
            foreach (var player in BasePlayer.activePlayerList)
            {
                if (player == null || !player.IsConnected || player.IsNpc) continue;
                string name = lang.GetLanguage(player.UserIDString) == "en" ? prize.NameEn : prize.NameZh;
                Say(player, "Winner", winner.displayName, prize.Amount, name);
            }
        }

        private void Announce(string key, params object[] args)
        {
            foreach (var player in BasePlayer.activePlayerList)
                if (player != null && player.IsConnected && !player.IsNpc) Say(player, key, args);
        }

        private void Say(BasePlayer player, string key, params object[] args)
        {
            SendReply(player, string.Format(lang.GetMessage(key, this, player.UserIDString), args));
        }

        private void RegisterMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Open"] = "Guess a number from 1 to 5 in global chat. You can guess once every {0:0} seconds. The round ends after {1:0} minutes without a valid guess.",
                ["TooSoon"] = "Wait {0:0} seconds before your next number guess.",
                ["TimedOut"] = "Number game ended because nobody guessed for a while. No prize this round.",
                ["Cancelled"] = "The number game has paused. No prize this round.",
                ["Winner"] = "{0} guessed correctly and won {1} × {2}!",
                ["Delivered"] = "Your prize was placed in your inventory: {0} × {1}.",
                ["InventoryFull"] = "Prize saved. Free at least {0} main-inventory slot(s), then type /guessclaim.",
                ["ClaimReminder"] = "You have an unclaimed number-game prize. Type /guessclaim.",
                ["NoClaim"] = "You have no outstanding number-game prize.",
                ["ClaimBusy"] = "Prize collection is busy. Type /guessclaim again shortly.",
                ["NeedsReview"] = "Prize delivery was interrupted. Contact an admin; do not claim again.",
                ["SaveFailed"] = "Prize storage is unavailable. Staff have been notified; no item was granted."
            }, this, "en");
            var zh = new Dictionary<string, string>
            {
                ["Open"] = "猜数字开始：在公共聊天输入 1～5。每人每 {0:0} 秒可猜一次；连续 {1:0} 分钟无人有效猜测则结束。",
                ["TooSoon"] = "还需等待 {0:0} 秒才能再猜数字。",
                ["TimedOut"] = "猜数字活动因长时间无人猜测而结束，本轮没有奖励。",
                ["Cancelled"] = "猜数字活动已暂停，本轮没有奖励。",
                ["Winner"] = "{0} 猜中了，获得 {1} × {2}！",
                ["Delivered"] = "奖励已放入你的背包：{0} × {1}。",
                ["InventoryFull"] = "奖励已保存。请在主物品栏腾出至少 {0} 格，再输入 /guessclaim。",
                ["ClaimReminder"] = "你有待领取的猜数字奖励，输入 /guessclaim 领取。",
                ["NoClaim"] = "你没有待领取的猜数字奖励。",
                ["ClaimBusy"] = "领奖繁忙，请稍后输入 /guessclaim。",
                ["NeedsReview"] = "奖励发放中断，请联系管理员核对，勿重复领取。",
                ["SaveFailed"] = "奖励记录暂时无法保存，已通知管理员；没有发放物品。"
            };
            lang.RegisterMessages(zh, this, "zh");
            lang.RegisterMessages(zh, this, "zh-CN");
        }
// BEGIN LOCAL RECORD JOURNAL (generated; edit src/shared/RecordJournal.cs)
// Independently implemented local record journal. Embedded by tools/sync-record-journal.py.
// Only plain record values cross this boundary; no game objects or background threads.
private sealed class RecordJournal
{
    private const int MaximumRecordBytes = 1024 * 1024;
    private const long MaximumJournalBytes = 64L * 1024 * 1024;
    private readonly string path, scope;
    private bool dirty, faulted, incompleteTail;
    public long Sequence { get; private set; }
    public long Bytes { get; private set; }
    private sealed class Frame
    {
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public int Version = 1;
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public string Scope;
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public long Sequence;
        [Newtonsoft.Json.JsonProperty(Required = Newtonsoft.Json.Required.Always)] public System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JToken> Values;
    }
    // Keep encoded decimal digits without sacrificing very small/large game floats.
    // The default JToken reader also interprets ISO-looking player/item names as dates.
    private sealed class RecordReader : Newtonsoft.Json.JsonTextReader
    {
        private readonly string json;
        private int line = 1, lineStart;
        public RecordReader(string value) : base(new System.IO.StringReader(value))
        { json = value; DateParseHandling = Newtonsoft.Json.DateParseHandling.None; CloseInput = true; }
        private static bool NumberCharacter(char value)
        { return value >= '0' && value <= '9' || value == '+' || value == '-' || value == '.' || value == 'e' || value == 'E'; }
        public override bool Read()
        {
            bool result = base.Read();
            if (!result || TokenType != Newtonsoft.Json.JsonToken.Float || !(Value is double)) return result;
            while (line < LineNumber && lineStart < json.Length)
            {
                while (lineStart < json.Length && json[lineStart] != '\r' && json[lineStart] != '\n') lineStart++;
                if (lineStart < json.Length && json[lineStart++] == '\r' && lineStart < json.Length && json[lineStart] == '\n') lineStart++;
                line++;
            }
            int end = lineStart + LinePosition, start = end;
            if (end > json.Length) return result;
            while (start > lineStart && NumberCharacter(json[start - 1])) start--;
            if (start < end && decimal.TryParse(json.Substring(start, end - start), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out decimal exact) && exact != 0 && (double)exact == (double)Value)
                SetToken(Newtonsoft.Json.JsonToken.Float, exact, false);
            return result;
        }
    }
    public RecordJournal(string file, string identity, long checkpoint, System.Action<string, Newtonsoft.Json.Linq.JToken> apply)
    {
        if (string.IsNullOrEmpty(identity) || checkpoint < 0) throw new System.IO.InvalidDataException("Invalid journal identity/checkpoint.");
        path = file; scope = identity; Sequence = checkpoint;
        if (!System.IO.File.Exists(path)) return;
        using (var stream = System.IO.File.OpenRead(path))
        using (var reader = new System.IO.BinaryReader(stream))
        using (var hash = System.Security.Cryptography.SHA256.Create())
        {
            Bytes = stream.Length;
            if (Bytes > MaximumJournalBytes) throw new System.IO.InvalidDataException("Journal size limit exceeded.");
            dirty = Bytes > 0;
            while (stream.Position < stream.Length)
            {
                // Only an incomplete last frame may be a torn append. Complete corruption fails closed.
                if (stream.Length - stream.Position < 8) { incompleteTail = true; break; }
                int length = reader.ReadInt32(), complement = reader.ReadInt32();
                if (length < 1 || length > MaximumRecordBytes || complement != ~length) throw new System.IO.InvalidDataException("Invalid journal length.");
                if (stream.Length - stream.Position < length + 32) { incompleteTail = true; break; }
                byte[] payload = reader.ReadBytes(length), checksum = reader.ReadBytes(32), actual = hash.ComputeHash(payload);
                for (int i = 0; i < actual.Length; i++) if (actual[i] != checksum[i]) throw new System.IO.InvalidDataException("Journal checksum mismatch.");
                Frame frame;
                using (var json = new RecordReader(System.Text.Encoding.UTF8.GetString(payload)))
                    frame = Newtonsoft.Json.JsonSerializer.Create(new Newtonsoft.Json.JsonSerializerSettings
                    { DateParseHandling = Newtonsoft.Json.DateParseHandling.None, CheckAdditionalContent = true }).Deserialize<Frame>(json);
                if (frame == null || frame.Version != 1 || string.IsNullOrEmpty(frame.Scope) || frame.Sequence < 1 ||
                    frame.Values == null || frame.Values.Count < 1 || frame.Values.Count > 4096) throw new System.IO.InvalidDataException("Invalid journal frame.");
                foreach (var entry in frame.Values) if (string.IsNullOrEmpty(entry.Key)) throw new System.IO.InvalidDataException("Invalid journal key.");
                if (frame.Scope != scope || frame.Sequence <= checkpoint) continue;
                if (Sequence == long.MaxValue || frame.Sequence != Sequence + 1) throw new System.IO.InvalidDataException("Journal sequence gap.");
                foreach (var entry in frame.Values) apply(entry.Key, entry.Value);
                Sequence = frame.Sequence;
            }
        }
    }
    public void Append(string key, object value)
    { Append(new System.Collections.Generic.Dictionary<string, object> { [key] = value }); }
    public void Append(System.Collections.Generic.Dictionary<string, object> values)
    {
        if (faulted) throw new System.IO.IOException("Journal failed; reload required.");
        if (incompleteTail) throw new System.IO.IOException("Checkpoint incomplete journal tail before appending.");
        try
        {
            if (values == null || values.Count < 1 || values.Count > 4096) throw new System.IO.InvalidDataException("Invalid journal batch.");
            var frame = new Frame { Scope = scope, Sequence = checked(Sequence + 1), Values = new System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JToken>() };
            foreach (var entry in values)
            {
                if (string.IsNullOrEmpty(entry.Key)) throw new System.IO.InvalidDataException("Empty journal key.");
                frame.Values.Add(entry.Key, entry.Value == null ? Newtonsoft.Json.Linq.JValue.CreateNull() : Newtonsoft.Json.Linq.JToken.FromObject(entry.Value));
            }
            byte[] payload = System.Text.Encoding.UTF8.GetBytes(Newtonsoft.Json.JsonConvert.SerializeObject(frame, Newtonsoft.Json.Formatting.None));
            if (payload.Length > MaximumRecordBytes || Bytes + payload.Length + 40 > MaximumJournalBytes) throw new System.IO.InvalidDataException("Journal capacity exceeded; checkpoint required.");
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            using (var stream = new System.IO.FileStream(path, System.IO.FileMode.Append, System.IO.FileAccess.Write, System.IO.FileShare.Read))
            using (var writer = new System.IO.BinaryWriter(stream))
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                writer.Write(payload.Length); writer.Write(~payload.Length); writer.Write(payload); writer.Write(hash.ComputeHash(payload));
                writer.Flush(); stream.Flush(true);
            }
            Bytes += payload.Length + 40; Sequence = frame.Sequence; dirty = true;
        }
        catch { faulted = true; throw; }
    }
    public void Checkpoint(System.Action<long> writeSnapshot, bool force = false)
    {
        if (faulted) throw new System.IO.IOException("Journal failed; uncertain writes cannot be checkpointed.");
        if (!dirty && !force) return;
        try
        {
            // Snapshot atomically commits Sequence before truncation. Retained old frames cannot regress it.
            writeSnapshot(Sequence);
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            using (var stream = new System.IO.FileStream(path, System.IO.FileMode.Create, System.IO.FileAccess.Write, System.IO.FileShare.Read)) stream.Flush(true);
            Bytes = 0; dirty = false; incompleteTail = false;
        }
        catch { faulted = true; throw; }
    }
}
// END LOCAL RECORD JOURNAL
// BEGIN SHARED REWARD FRAME BUDGET (generated; edit src/shared/RewardFrameBudget.cs)
// Main-thread-only slot shared by independently compiled challenge plugins.
// Only primitive data is shared, so plugin reloads cannot retain old game/plugin objects.
private static class RewardFrameBudget
{
    private const int Ordinary = 0, HeliReward = 1, LastGranted = 2;
    private const uint WaitLeaseFrames = 8;
    private static int[] slot;
    private static long[] turns;

    public static bool TryTake(int frame) => TryTake(frame, Ordinary);
    public static bool TryTakeHeliReward(int frame) => TryTake(frame, HeliReward);

    public static void CancelHeliRewardWait()
    {
        if (turns != null) turns[HeliReward] = -1;
    }

    private static bool TryTake(int frame, int lane)
    {
        if (slot == null)
        {
            // Keep the original slot during rolling upgrades so old consumers
            // still share the same one-grant-per-frame ceiling.
            const string key = "owalabuy.rustserver.reward-frame-budget.v1";
            slot = System.AppDomain.CurrentDomain.GetData(key) as int[];
            if (slot == null || slot.Length != 1)
            {
                slot = new[] { int.MinValue };
                System.AppDomain.CurrentDomain.SetData(key, slot);
            }
        }
        if (turns == null)
        {
            const string key = "owalabuy.rustserver.reward-frame-turns.v1";
            turns = System.AppDomain.CurrentDomain.GetData(key) as long[];
            if (turns == null)
            {
                turns = new long[] { -1, -1, -1 };
                System.AppDomain.CurrentDomain.SetData(key, turns);
            }
        }
        long otherWait = turns[1 - lane];
        bool otherWaiting = otherWait >= 0 && unchecked((uint)(frame - (int)otherWait)) <= WaitLeaseFrames;
        // A denied group gets the next turn after the previous winner. A short
        // lease releases the turn if its queue stops calling back.
        if (slot[0] == frame || (turns[LastGranted] == lane && otherWaiting))
        {
            turns[lane] = unchecked((uint)frame);
            return false;
        }
        slot[0] = frame;
        turns[LastGranted] = lane;
        turns[lane] = -1;
        return true;
    }
}
// END SHARED REWARD FRAME BUDGET
    }
}
