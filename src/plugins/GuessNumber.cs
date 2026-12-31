using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Libraries.Covalence;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Guess Number", "OWALabuy", "1.0.0")]
    [Description("Periodic 1-5 global chat guessing game with weighted item prizes and clean Oxide JSON claims.")]
    public sealed class GuessNumber : RustPlugin
    {
        [PluginReference]
        private Plugin BetterChat;

        private PluginConfig settings;
        private StoreData store;
        private bool ready;
        private bool dirty;
        private bool dataLoadFailed;

        private Timer tickTimer;
        private Timer saveTimer;
        private Timer debounceSaveTimer;

        // Round runtime state
        private bool roundOpen;
        private int answer;
        private DateTime nextRoundUtc;
        private DateTime lastValidGuessUtc;
        private readonly Dictionary<ulong, DateTime> lastGuessByPlayer = new Dictionary<ulong, DateTime>();

        #region Config & Data Models

        private sealed class PrizeEntry
        {
            [JsonProperty("Item shortname")] public string Shortname = string.Empty;
            [JsonProperty("Amount")] public int Amount = 1;
            [JsonProperty("Weight out of 1000")] public int Weight = 100;
            [JsonProperty("Chinese name")] public string NameZh = string.Empty;
            [JsonProperty("English name")] public string NameEn = string.Empty;
            [JsonProperty("Russian name")] public string NameRu = string.Empty;
        }

        private sealed class PluginConfig
        {
            [JsonProperty("Enabled")] public bool Enabled = false;
            [JsonProperty("Minutes between rounds after a round ends")] public float IntervalMinutes = 60f;
            [JsonProperty("Seconds without a valid guess before a round ends")] public float InactivitySeconds = 300f;
            [JsonProperty("Seconds between valid guesses from one player")] public float PlayerCooldownSeconds = 5f;
            [JsonProperty("Prize pool", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<PrizeEntry> Prizes = DefaultPrizes();
        }

        private sealed class ClaimRecord
        {
            public long Id;
            public ulong PlayerId;
            public string Shortname = string.Empty;
            public int Amount;
            public string State = "pending";
        }

        private sealed class StoreData
        {
            public string WipeId = string.Empty;
            public long NextClaimId = 1;
            public List<ClaimRecord> Claims = new List<ClaimRecord>();
        }

        private static List<PrizeEntry> DefaultPrizes()
        {
            return new List<PrizeEntry>
            {
                new PrizeEntry { Shortname = "cloth", Amount = 300, Weight = 100, NameZh = "布", NameEn = "cloth", NameRu = "ткань" },
                new PrizeEntry { Shortname = "lowgradefuel", Amount = 200, Weight = 100, NameZh = "低级燃料", NameEn = "low grade fuel", NameRu = "топливо низкого качества" },
                new PrizeEntry { Shortname = "metal.fragments", Amount = 1500, Weight = 100, NameZh = "金属碎片", NameEn = "metal fragments", NameRu = "фрагменты металла" },
                new PrizeEntry { Shortname = "ammo.rifle", Amount = 120, Weight = 80, NameZh = "5.56 子弹", NameEn = "5.56 ammo", NameRu = "патроны 5,56 мм" },
                new PrizeEntry { Shortname = "syringe.medical", Amount = 20, Weight = 120, NameZh = "医疗针", NameEn = "medical syringes", NameRu = "медицинские шприцы" },
                new PrizeEntry { Shortname = "largemedkit", Amount = 10, Weight = 80, NameZh = "大医疗箱", NameEn = "large medkits", NameRu = "большие аптечки" },
                new PrizeEntry { Shortname = "scrap", Amount = 500, Weight = 100, NameZh = "废料", NameEn = "scrap", NameRu = "металлолом" },
                new PrizeEntry { Shortname = "metal.refined", Amount = 200, Weight = 70, NameZh = "高品质金属", NameEn = "high quality metal", NameRu = "металл высокого качества" },
                new PrizeEntry { Shortname = "ammo.rocket.basic", Amount = 3, Weight = 50, NameZh = "普通火箭弹", NameEn = "rockets", NameRu = "обычные ракеты" },
                new PrizeEntry { Shortname = "ammo.rocket.hv", Amount = 7, Weight = 50, NameZh = "高速火箭弹", NameEn = "high velocity rockets", NameRu = "скоростные ракеты" },
                new PrizeEntry { Shortname = "explosive.timed", Amount = 2, Weight = 30, NameZh = "C4", NameEn = "C4", NameRu = "взрывчатка C4" },
                new PrizeEntry { Shortname = "rocket.launcher", Amount = 1, Weight = 40, NameZh = "火箭发射器", NameEn = "rocket launcher", NameRu = "ракетница" },
                new PrizeEntry { Shortname = "rifle.ak", Amount = 1, Weight = 75, NameZh = "AK", NameEn = "AK", NameRu = "AK" },
                new PrizeEntry { Shortname = "largebackpack", Amount = 1, Weight = 5, NameZh = "大背包", NameEn = "large backpack", NameRu = "большой рюкзак" }
            };
        }

        protected override void LoadDefaultConfig()
        {
            settings = new PluginConfig();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<PluginConfig>() ?? new PluginConfig();
            }
            catch (Exception ex)
            {
                PrintWarning("Invalid GuessNumber config; disabling: " + ex.Message);
                settings = new PluginConfig { Enabled = false };
            }
        }

        protected override void SaveConfig()
        {
            Config.WriteObject(settings, true);
        }

        private bool ValidateConfig()
        {
            if (settings == null || !settings.Enabled) return false;
            if (settings.IntervalMinutes < 1f || settings.IntervalMinutes > 1440f) return false;
            if (settings.InactivitySeconds < 10f || settings.InactivitySeconds > 3600f) return false;
            if (settings.PlayerCooldownSeconds < 1f || settings.PlayerCooldownSeconds > 60f) return false;
            if (settings.Prizes == null || settings.Prizes.Count == 0) return false;

            int sum = 0;
            foreach (PrizeEntry p in settings.Prizes)
            {
                if (p == null || string.IsNullOrEmpty(p.Shortname) || p.Amount < 1 || p.Amount > 100000 || p.Weight < 1) return false;
                if (ItemManager.FindItemDefinition(p.Shortname) == null)
                {
                    PrintError("Unknown GuessNumber prize item: " + p.Shortname);
                    return false;
                }
                sum += p.Weight;
            }
            if (sum != 1000)
            {
                PrintError("GuessNumber prize weights must sum to 1000 (current=" + sum + ").");
                return false;
            }
            return true;
        }

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Open"] = "<color=#7EC8E3>[Ministry of Truth]</color> Thought-sync inspection! Type 1-5 in chat to match Big Cat's mind. First match wins rations ({0}s cooldown; closes after {1:0.#} min).",
                ["TooSoon"] = "Wait {0}s before guessing again.",
                ["TimedOut"] = "<color=#7EC8E3>[Ministry of Truth]</color> Nobody matched Big Cat's thoughts. This inspection has been filed into the memory hole.",
                ["Cancelled"] = "<color=#7EC8E3>[Ministry of Truth]</color> Thought-sync inspection cancelled.",
                ["Winner"] = "<color=#7EC8E3>[Ministry of Truth]</color> Resident {0} achieved perfect mind-sync with Big Cat! Approved rations: {1}x {2}.",
                ["Delivered"] = "Delivered {0}x {1} to your inventory.",
                ["InventoryFull"] = "Prize saved. Free {0} inventory slot(s), then run /guessclaim.",
                ["ClaimReminder"] = "<color=#7EC8E3>[Ministry of Truth]</color> You have unclaimed thought-sync rations. Run /guessclaim.",
                ["NoClaim"] = "No unclaimed prizes waiting.",
                ["ClaimBusy"] = "Claim already in progress. Try again shortly.",
                ["NeedsReview"] = "Delivery interrupted. Contact staff.",
                ["SaveFailed"] = "Failed to save prize record. Try again."
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["Open"] = "<color=#7EC8E3>[真理部]</color> 思想同步抽查：公屏回复 1-5 猜大猫此刻所想，首个心意相通者领配给；每人间隔 {0} 秒，{1:0.#} 分钟无人答中自动归档。",
                ["TooSoon"] = "慢点，隔 {0} 秒再猜。",
                ["TimedOut"] = "<color=#7EC8E3>[真理部]</color> 无人猜中大猫心思。本次抽查记录已移入记忆洞。",
                ["Cancelled"] = "<color=#7EC8E3>[真理部]</color> 本轮思想抽查已取消。",
                ["Winner"] = "<color=#7EC8E3>[真理部]</color> 居民 {0} 精准读懂了大猫意志！特批配给：{1} × {2}。",
                ["Delivered"] = "已发放 {0} × {1} 到主背包。",
                ["InventoryFull"] = "奖品已暂存。主背包腾出 {0} 格后输 /guessclaim 补领。",
                ["ClaimReminder"] = "<color=#7EC8E3>[真理部]</color> 你有待签收的思想同步配给，输 /guessclaim 领取。",
                ["NoClaim"] = "没有待领的奖品。",
                ["ClaimBusy"] = "正在发奖，稍等。",
                ["NeedsReview"] = "发奖中断，请联系管理员核对。",
                ["SaveFailed"] = "奖品保存失败，稍后再试。"
            };

            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["Open"] = "<color=#7EC8E3>[Министерство правды]</color> Проверка единомыслия! Угадайте число Большого Кота (1–5) в общем чате. Первому угадавшему — паёк. Попытка раз в {0} с. Если {1:0.#} мин не будет зачтённых попыток, дело уйдёт в архив.",
                ["TooSoon"] = "Следующая попытка через {0} с.",
                ["TimedOut"] = "<color=#7EC8E3>[Министерство правды]</color> Никто не угадал, о чём думает Большой Кот. Протокол проверки отправлен в дыру памяти.",
                ["Cancelled"] = "<color=#7EC8E3>[Министерство правды]</color> Проверка единомыслия отменена.",
                ["Winner"] = "<color=#7EC8E3>[Министерство правды]</color> Житель {0} мыслит в точности как Большой Кот! Назначен особый паёк: {2} × {1}.",
                ["Delivered"] = "В инвентарь добавлено: {1} × {0}.",
                ["InventoryFull"] = "Приз сохранён. Нужно свободных ячеек: {0}. Освободите место в основном инвентаре и введите /guessclaim.",
                ["ClaimReminder"] = "<color=#7EC8E3>[Министерство правды]</color> Вас ждёт паёк за единомыслие. Получить его можно командой /guessclaim.",
                ["NoClaim"] = "Невостребованных призов нет.",
                ["ClaimBusy"] = "Приз уже выдаётся. Подождите немного.",
                ["NeedsReview"] = "Выдача прервалась. Обратитесь к администрации для проверки.",
                ["SaveFailed"] = "Не удалось сохранить приз. Попробуйте ещё раз."
            };
            lang.RegisterMessages(ru, this, "ru");
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string code = lang.GetLanguage(player?.UserIDString) ?? "en";
            string format = lang.GetMessageByLanguage(key, this,
                code.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : code);
            if (string.IsNullOrEmpty(format)) return key;
            if (args == null || args.Length == 0) return format;
            CultureInfo culture = code.StartsWith("ru", StringComparison.OrdinalIgnoreCase)
                ? CultureInfo.GetCultureInfo("ru-RU")
                : CultureInfo.InvariantCulture;
            return string.Format(culture, format, args);
        }

        // Old configurations can lack Russian names, and a pending prize can outlive its pool entry.
        private static readonly List<PrizeEntry> DefaultPrizeNames = DefaultPrizes();

        private static string RussianPrizeFallback(string shortname, string english = null)
        {
            string russian = DefaultPrizeNames.Find(p => p.Shortname == shortname)?.NameRu;
            if (!string.IsNullOrWhiteSpace(russian)) return russian;
            if (!string.IsNullOrWhiteSpace(english)) return english;
            return ItemManager.FindItemDefinition(shortname)?.displayName?.english ?? "приз";
        }

        private string PrizeName(BasePlayer player, PrizeEntry prize)
        {
            string code = player != null ? lang.GetLanguage(player.UserIDString) : "zh-CN";
            if (!string.IsNullOrEmpty(code) && code.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
            {
                return !string.IsNullOrWhiteSpace(prize.NameRu)
                    ? prize.NameRu
                    : RussianPrizeFallback(prize.Shortname, prize.NameEn);
            }
            if (!string.IsNullOrEmpty(code) && code.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            {
                return !string.IsNullOrEmpty(prize.NameZh) ? prize.NameZh : (!string.IsNullOrEmpty(prize.NameEn) ? prize.NameEn : prize.Shortname);
            }
            return !string.IsNullOrEmpty(prize.NameEn) ? prize.NameEn : (!string.IsNullOrEmpty(prize.NameZh) ? prize.NameZh : prize.Shortname);
        }

        private string PrizeNameByShortname(BasePlayer player, string shortname)
        {
            if (settings?.Prizes != null)
            {
                foreach (PrizeEntry p in settings.Prizes)
                {
                    if (p.Shortname == shortname) return PrizeName(player, p);
                }
            }
            string language = player == null ? null : lang.GetLanguage(player.UserIDString);
            return language?.StartsWith("ru", StringComparison.OrdinalIgnoreCase) == true
                ? RussianPrizeFallback(shortname)
                : (ItemManager.FindItemDefinition(shortname)?.displayName?.english ?? shortname);
        }

        #endregion

        #region Lifecycle & Persistence

        private void Init()
        {
            LoadStore();
        }

        private void OnServerInitialized()
        {
            if (store == null)
            {
                LoadStore();
            }
            if (dataLoadFailed)
            {
                ready = false;
                PrintError("GuessNumber paused because existing data file failed to load. Fix or restore the data file and reload; original file will NOT be overwritten.");
                return;
            }

            ReconcileWipeState();
            ready = ValidateConfig();
            nextRoundUtc = DateTime.UtcNow.AddMinutes(Math.Max(1f, settings?.IntervalMinutes ?? 60f));

            tickTimer = timer.Every(1f, TickRound);
            saveTimer = timer.Every(30f, () => SaveStore(false));
        }

        private void OnNewSave(string filename)
        {
            if (dataLoadFailed || store == null) return;
            int cleared = store.Claims?.Count ?? 0;
            store.Claims?.Clear();
            store.WipeId = SaveRestore.WipeId ?? string.Empty;
            dirty = true;
            SaveStore(true);
            if (cleared > 0)
            {
                Puts($"New wipe detected: cleared {cleared} unclaimed GuessNumber prize(s) from previous wipe.");
            }
        }

        private void OnServerSave()
        {
            SaveStore(false);
        }

        private void Unload()
        {
            tickTimer?.Destroy();
            tickTimer = null;
            saveTimer?.Destroy();
            saveTimer = null;
            debounceSaveTimer?.Destroy();
            debounceSaveTimer = null;

            try
            {
                if (roundOpen)
                {
                    roundOpen = false;
                    BroadcastLocalized("Cancelled");
                }

                SaveStore(false);
            }
            finally
            {
                ready = false;
                lastGuessByPlayer.Clear();
            }
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (player == null || player.IsNpc || dataLoadFailed || store == null) return;
            if (!HasOpenClaim(player.userID)) return;

            timer.Once(3f, () =>
            {
                if (player != null && player.IsConnected && !dataLoadFailed && HasOpenClaim(player.userID))
                {
                    SendReply(player, Msg(player, "ClaimReminder"));
                }
            });
        }

        private void LoadStore()
        {
            dataLoadFailed = false;
            StoreData loaded = null;
            if (Interface.Oxide.DataFileSystem.ExistsDatafile(Name))
            {
                try
                {
                    loaded = Interface.Oxide.DataFileSystem.ReadObject<StoreData>(Name);
                    if (loaded == null)
                    {
                        dataLoadFailed = true;
                        PrintError("GuessNumber data file exists but deserialized to null; write-back locked to protect original save.");
                        store = new StoreData();
                        return;
                    }
                }
                catch (Exception ex)
                {
                    dataLoadFailed = true;
                    PrintError("Failed reading existing GuessNumber data; write-back locked to protect original save: " + ex.Message);
                    store = new StoreData();
                    return;
                }
            }

            store = loaded ?? new StoreData();
            if (store.WipeId == null) store.WipeId = string.Empty;
            if (store.Claims == null) store.Claims = new List<ClaimRecord>();

            // Preserve NextClaimId and all pending/delivering claims; prune old paid records to keep file small
            var kept = new List<ClaimRecord>();
            long maxId = 0;
            foreach (ClaimRecord c in store.Claims)
            {
                if (c == null) continue;
                if (c.Id > maxId) maxId = c.Id;
                if (c.State == "pending" || c.State == "delivering")
                {
                    kept.Add(c);
                }
            }
            if (store.NextClaimId <= maxId) store.NextClaimId = maxId + 1;
            if (kept.Count != store.Claims.Count)
            {
                store.Claims = kept;
                dirty = true;
            }
        }

        private void ReconcileWipeState()
        {
            if (dataLoadFailed || store == null) return;
            string currentWipe = SaveRestore.WipeId ?? string.Empty;
            if (string.IsNullOrEmpty(currentWipe)) return;

            if (string.IsNullOrEmpty(store.WipeId))
            {
                // Seamless upgrade mid-wipe: stamp current WipeId without wiping current wipe's claims
                store.WipeId = currentWipe;
                dirty = true;
                SaveStore(true);
                return;
            }

            if (store.WipeId != currentWipe)
            {
                int cleared = store.Claims.Count;
                store.Claims.Clear();
                store.WipeId = currentWipe;
                dirty = true;
                SaveStore(true);
                Puts($"New wipe detected: cleared {cleared} unclaimed GuessNumber prize(s) from previous wipe.");
            }
        }

        private void ScheduleSave()
        {
            if (dataLoadFailed || store == null) return;
            dirty = true;
            if (debounceSaveTimer != null) return;
            debounceSaveTimer = timer.Once(2f, () =>
            {
                debounceSaveTimer = null;
                SaveStore(false);
            });
        }

        private void SaveStore(bool force)
        {
            debounceSaveTimer?.Destroy();
            debounceSaveTimer = null;
            if (dataLoadFailed || store == null || (!dirty && !force)) return;
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(Name, store);
                dirty = false;
            }
            catch (Exception ex)
            {
                PrintError("Failed to save GuessNumber data: " + ex.Message);
            }
        }

        #endregion

        #region Round Loop & BetterChat Hook

        private void TickRound()
        {
            if (!ready) return;

            DateTime now = DateTime.UtcNow;
            if (roundOpen)
            {
                if (BetterChat == null || !BetterChat.IsLoaded)
                {
                    CloseRound("Cancelled");
                    return;
                }
                if ((now - lastValidGuessUtc).TotalSeconds >= settings.InactivitySeconds)
                {
                    CloseRound("TimedOut");
                }
                return;
            }

            if (now < nextRoundUtc) return;
            if (BetterChat == null || !BetterChat.IsLoaded) return;

            if (CountOnlinePlayers() == 0)
            {
                nextRoundUtc = now.AddMinutes(1);
                return;
            }

            answer = UnityEngine.Random.Range(1, 6);
            roundOpen = true;
            lastValidGuessUtc = now;
            lastGuessByPlayer.Clear();
            BroadcastLocalized("Open", Mathf.RoundToInt(settings.PlayerCooldownSeconds), settings.InactivitySeconds / 60f);
        }

        private void CloseRound(string noticeKey)
        {
            roundOpen = false;
            lastGuessByPlayer.Clear();
            nextRoundUtc = DateTime.UtcNow.AddMinutes(settings.IntervalMinutes);
            if (!string.IsNullOrEmpty(noticeKey))
            {
                BroadcastLocalized(noticeKey);
            }
        }

        private object OnBetterChat(Dictionary<string, object> messageData)
        {
            if (!ready || !roundOpen || messageData == null) return null;

            if (messageData.TryGetValue("ChatChannel", out object chObj) && chObj != null
                && !string.Equals(chObj.ToString(), "Global", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (!messageData.TryGetValue("Message", out object msgObj) || !(msgObj is string rawMsg)) return null;
            string trimmed = rawMsg.Trim();
            if (trimmed.Length != 1 || trimmed[0] < '1' || trimmed[0] > '5') return null;

            if (!messageData.TryGetValue("Player", out object playerObj) || !(playerObj is IPlayer iPlayer)) return null;
            BasePlayer player = iPlayer.Object as BasePlayer;
            if (player == null || player.IsNpc || !player.IsConnected) return null;

            DateTime now = DateTime.UtcNow;
            if (lastGuessByPlayer.TryGetValue(player.userID, out DateTime prev))
            {
                double rem = settings.PlayerCooldownSeconds - (now - prev).TotalSeconds;
                if (rem > 0)
                {
                    SendReply(player, Msg(player, "TooSoon", Math.Ceiling(rem)));
                    if (messageData.TryGetValue("CancelOption", out object opt) && opt != null && opt.GetType().IsEnum)
                    {
                        messageData["CancelOption"] = Enum.ToObject(opt.GetType(), 2);
                    }
                    return messageData;
                }
            }

            lastGuessByPlayer[player.userID] = now;
            lastValidGuessUtc = now;

            int guess = trimmed[0] - '0';
            if (guess != answer) return null;

            // Winner!
            roundOpen = false;
            lastGuessByPlayer.Clear();
            nextRoundUtc = now.AddMinutes(settings.IntervalMinutes);

            PrizeEntry prize = RollPrize();
            var claim = new ClaimRecord
            {
                Id = store.NextClaimId++,
                PlayerId = player.userID,
                Shortname = prize.Shortname,
                Amount = prize.Amount,
                State = "pending"
            };
            store.Claims.Add(claim);
            ScheduleSave();

            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || p.IsNpc || !p.IsConnected) continue;
                SendReply(p, Msg(p, "Winner", player.displayName, prize.Amount, PrizeName(p, prize)));
            }

            TryDeliverClaim(player, claim);
            return null;
        }

        private PrizeEntry RollPrize()
        {
            int roll = UnityEngine.Random.Range(0, 1000);
            int acc = 0;
            foreach (PrizeEntry p in settings.Prizes)
            {
                acc += p.Weight;
                if (roll < acc) return p;
            }
            return settings.Prizes[settings.Prizes.Count - 1];
        }

        #endregion

        #region Claims & Commands

        [ChatCommand("guessclaim")]
        private void CmdClaim(BasePlayer player, string cmd, string[] args)
        {
            if (player == null || player.IsNpc || dataLoadFailed || store == null) return;

            var pending = new List<ClaimRecord>();
            bool hasReview = false;
            foreach (ClaimRecord c in store.Claims)
            {
                if (c.PlayerId != player.userID) continue;
                if (c.State == "pending") pending.Add(c);
                else if (c.State == "delivering") hasReview = true;
            }

            if (pending.Count == 0)
            {
                SendReply(player, Msg(player, hasReview ? "NeedsReview" : "NoClaim"));
                return;
            }

            foreach (ClaimRecord c in pending)
            {
                if (!TryDeliverClaim(player, c)) break;
            }
        }

        [ConsoleCommand("guessnumber.status")]
        private void CmdStatus(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null) return;
            arg.ReplyWith(
                $"enabled={settings?.Enabled == true} ready={ready} open={roundOpen} " +
                $"betterchat={BetterChat?.IsLoaded == true} next_utc={nextRoundUtc:O} outstanding={store?.Claims?.Count ?? 0}");
        }

        [ConsoleCommand("guessnumber.claims")]
        private void CmdClaims(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null) return;
            if (store == null || store.Claims.Count == 0)
            {
                arg.ReplyWith("No outstanding claims.");
                return;
            }

            var lines = new List<string>();
            foreach (ClaimRecord c in store.Claims)
            {
                lines.Add($"id={c.Id} player={c.PlayerId} item={c.Shortname} amount={c.Amount} state={c.State}");
            }
            arg.ReplyWith(string.Join("\n", lines));
        }

        [ConsoleCommand("guessnumber.resolve")]
        private void CmdResolve(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null) return;
            long id = arg.GetLong(0, 0L);
            string action = arg.GetString(1, string.Empty).ToLowerInvariant();
            if (id <= 0 || (action != "paid" && action != "retry"))
            {
                arg.ReplyWith("Usage: guessnumber.resolve <claim-id> paid|retry");
                return;
            }

            ClaimRecord target = store?.Claims.Find(c => c.Id == id);
            if (target == null || target.State != "delivering")
            {
                arg.ReplyWith("No delivering claim found for id=" + id);
                return;
            }

            if (action == "paid")
            {
                store.Claims.Remove(target);
            }
            else
            {
                target.State = "pending";
            }
            dirty = true;
            SaveStore(true);
            arg.ReplyWith($"Claim {id} resolved as {action}.");
        }

        private bool TryDeliverClaim(BasePlayer player, ClaimRecord claim)
        {
            if (player == null || !player.IsConnected || player.IsDead() || claim == null || claim.State != "pending") return false;

            ItemDefinition def = ItemManager.FindItemDefinition(claim.Shortname);
            if (def == null) return false;

            int stackLimit = Math.Max(1, def.stackable);
            int neededSlots = (claim.Amount + stackLimit - 1) / stackLimit;
            ItemContainer main = player.inventory?.containerMain;
            ItemContainer wearBackpack = player.inventory?.GetBackpackWithInventory()?.contents;
            bool canUseWearBackpack = wearBackpack != null && def.GetComponent<ItemModBackpack>() == null;
            int freeSlots = (main != null ? (main.capacity - main.itemList.Count) : 0)
                + (canUseWearBackpack ? (wearBackpack.capacity - wearBackpack.itemList.Count) : 0);
            if (main == null || freeSlots < neededSlots)
            {
                SendReply(player, Msg(player, "InventoryFull", neededSlots));
                return false;
            }

            int remaining = claim.Amount;
            int delivered = 0;

            try
            {
                while (remaining > 0)
                {
                    int chunk = Math.Min(remaining, stackLimit);
                    Item item = ItemManager.Create(def, chunk);
                    if (item == null)
                    {
                        break;
                    }
                    if (!item.MoveToContainer(main) && (!canUseWearBackpack || !item.MoveToContainer(wearBackpack)))
                    {
                        int leftInItem = Mathf.Clamp(item.amount, 0, chunk);
                        item.Remove();
                        int partialAccepted = chunk - leftInItem;
                        if (partialAccepted > 0)
                        {
                            remaining -= partialAccepted;
                            delivered += partialAccepted;
                        }
                        break;
                    }
                    remaining -= chunk;
                    delivered += chunk;
                }
            }
            catch (Exception ex)
            {
                PrintError("GuessNumber delivery exception: " + ex);
            }

            if (delivered > 0 && player.IsConnected)
            {
                player.Command("note.inv", def.itemid, delivered, string.Empty, (int)BaseEntity.GiveItemReason.PickedUp);
            }

            if (remaining == 0)
            {
                store.Claims.Remove(claim);
                ScheduleSave();
                SendReply(player, Msg(player, "Delivered", delivered, PrizeNameByShortname(player, claim.Shortname)));
                return true;
            }

            if (delivered > 0)
            {
                claim.Amount = remaining;
                claim.State = "pending";
                ScheduleSave();
                int remSlots = (remaining + stackLimit - 1) / stackLimit;
                SendReply(player, Msg(player, "InventoryFull", remSlots));
            }
            return false;
        }

        private bool HasOpenClaim(ulong userId)
        {
            if (store?.Claims == null) return false;
            for (int i = 0; i < store.Claims.Count; i++)
            {
                if (store.Claims[i].PlayerId == userId) return true;
            }
            return false;
        }

        private static int CountOnlinePlayers()
        {
            int count = 0;
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p != null && !p.IsNpc && p.IsConnected) count++;
            }
            return count;
        }

        private void BroadcastLocalized(string key, params object[] args)
        {
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || p.IsNpc || !p.IsConnected) continue;
                SendReply(p, Msg(p, key, args));
            }
        }

        #endregion
    }
}
