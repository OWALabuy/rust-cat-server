using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Libraries.Covalence;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Guess Number", "OWALabuy", "0.1.0")]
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
            public long NextClaimId = 1;
            public List<Claim> Claims = new List<Claim>();
        }

        private Settings settings;
        private SavedData data;
        private bool ready;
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
            try { data = Interface.Oxide.DataFileSystem.ReadObject<SavedData>(Name) ?? new SavedData(); }
            catch (Exception e)
            {
                PrintError("Unable to read claims; activity disabled to protect rewards: " + e);
                return;
            }
            if (data.Claims == null) data.Claims = new List<Claim>();
            if (data.NextClaimId < 1) data.NextClaimId = 1;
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
            foreach (var claim in data.Claims)
                if (claim.State == "delivering") reviewCount++;
            if (reviewCount > 0) PrintWarning(reviewCount + " interrupted claim(s) require guessnumber.claims and guessnumber.resolve.");
        }

        private void Unload()
        {
            if (roundOpen) Announce("Cancelled");
            roundOpen = false;
            SaveData();
        }

        private void OnServerSave() => SaveData();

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
            if (!roundOpen || messageData == null ||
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
            if (!SaveData())
            {
                ready = false;
                PrintError("Prize claim could not be saved; activity stopped before item delivery.");
                Say(player, "SaveFailed");
                return null;
            }
            AnnounceWinner(player, prize);
            TryDeliver(player, claim);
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
            if (player == null || !player.IsConnected || player.IsNpc || data == null) return;
            bool found = false;
            foreach (var claim in data.Claims)
            {
                if (claim.PlayerId != player.userID || claim.State == "paid") continue;
                found = true;
                if (claim.State == "pending") TryDeliver(player, claim);
                else Say(player, "NeedsReview", claim.Id);
            }
            if (!found) Say(player, "NoClaim");
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || data == null) return;
            foreach (var claim in data.Claims)
                if (claim.PlayerId == player.userID && claim.State != "paid")
                {
                    timer.Once(3f, () => { if (player != null && player.IsConnected) Say(player, "ClaimReminder"); });
                    return;
                }
        }

        private void TryDeliver(BasePlayer player, Claim claim)
        {
            if (claim.State != "pending") return;
            var definition = ItemManager.FindItemDefinition(claim.Shortname);
            if (definition == null) { PrintError("Claim " + claim.Id + " has unknown item " + claim.Shortname); return; }
            int stackSize = Math.Max(1, definition.stackable);
            int needed = (claim.Amount + stackSize - 1) / stackSize;
            var main = player.inventory?.containerMain;
            if (main == null || main.capacity - main.itemList.Count < needed)
            {
                Say(player, "InventoryFull", needed);
                return;
            }

            var items = new List<Item>();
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
            if (!SaveData())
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
                if (!SaveData()) PrintError("Could not save failed delivery for claim " + claim.Id);
                if (moved == 0) Say(player, "InventoryFull", needed);
                else { Say(player, "NeedsReview", claim.Id); PrintError("Partial delivery of claim " + claim.Id); }
                return;
            }

            claim.State = "paid";
            if (!SaveData()) PrintError("Paid claim " + claim.Id + " was not saved; inspect before resolving after restart.");
            string displayName = definition.displayName.english;
            foreach (var prize in settings.Prizes)
                if (prize.Shortname == claim.Shortname)
                {
                    displayName = lang.GetLanguage(player.UserIDString) == "en" ? prize.NameEn : prize.NameZh;
                    break;
                }
            Say(player, "Delivered", claim.Amount, displayName);
        }

        [ConsoleCommand("guessnumber.claims")]
        private void ClaimsCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null || data == null) return;
            int count = 0;
            foreach (var claim in data.Claims)
            {
                if (claim.State == "paid") continue;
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

        private int OutstandingCount()
        {
            if (data == null || data.Claims == null) return 0;
            int count = 0;
            foreach (var claim in data.Claims) if (claim.State != "paid") count++;
            return count;
        }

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
            foreach (var claim in data.Claims)
            {
                if (claim.Id != id || claim.State != "delivering") continue;
                string old = claim.State;
                claim.State = arg.Args[1].ToString() == "paid" ? "paid" : "pending";
                if (!SaveData()) { claim.State = old; arg.ReplyWith("Save failed; unchanged on disk."); return; }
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

        private bool SaveData()
        {
            if (data == null) return false;
            try { Interface.Oxide.DataFileSystem.WriteObject(Name, data); return true; }
            catch (Exception e) { PrintError("Unable to save GuessNumber data: " + e); return false; }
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
                ["Cancelled"] = "Number game ended because the plugin reloaded or chat became unavailable. No prize this round.",
                ["Winner"] = "{0} guessed correctly and won {1} × {2}!",
                ["Delivered"] = "Your prize was placed in your inventory: {0} × {1}.",
                ["InventoryFull"] = "Prize saved. Free at least {0} main-inventory slot(s), then type /guessclaim.",
                ["ClaimReminder"] = "You have an unclaimed number-game prize. Type /guessclaim.",
                ["NoClaim"] = "You have no outstanding number-game prize.",
                ["NeedsReview"] = "Prize claim #{0} needs staff review after an interrupted delivery. It will not be paid twice automatically.",
                ["SaveFailed"] = "Prize storage is unavailable. Staff have been notified; no item was granted."
            }, this, "en");
            var zh = new Dictionary<string, string>
            {
                ["Open"] = "猜数字开始：在公共聊天输入 1～5。每人每 {0:0} 秒可猜一次；连续 {1:0} 分钟无人有效猜测则结束。",
                ["TooSoon"] = "还需等待 {0:0} 秒才能再猜数字。",
                ["TimedOut"] = "猜数字活动因长时间无人猜测而结束，本轮没有奖励。",
                ["Cancelled"] = "猜数字活动因插件重载或聊天服务不可用而结束，本轮没有奖励。",
                ["Winner"] = "{0} 猜中了，获得 {1} × {2}！",
                ["Delivered"] = "奖励已放入你的背包：{0} × {1}。",
                ["InventoryFull"] = "奖励已保存。请在主物品栏腾出至少 {0} 格，再输入 /guessclaim。",
                ["ClaimReminder"] = "你有待领取的猜数字奖励，输入 /guessclaim 领取。",
                ["NoClaim"] = "你没有待领取的猜数字奖励。",
                ["NeedsReview"] = "奖励记录 #{0} 在发放时中断，需管理员核对，不会自动重复发放。",
                ["SaveFailed"] = "奖励记录暂时无法保存，已通知管理员；没有发放物品。"
            };
            lang.RegisterMessages(zh, this, "zh");
            lang.RegisterMessages(zh, this, "zh-CN");
        }
    }
}
