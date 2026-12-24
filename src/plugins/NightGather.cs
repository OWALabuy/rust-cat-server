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

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["NightStart"] = "<color=#F5C97A>[Ministry of Plenty]</color> Night shift bell: {0}x manual gather ({1}). Refusing sleep is proof of devotion to Big Cat.",
                ["NightEnd"] = "<color=#F5C97A>[Ministry of Plenty]</color> Dawn breaks. Manual gather is back to 1x; do not pine for the night shift — maintain full enthusiasm."
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["NightStart"] = "<color=#F5C97A>[富裕部]</color> 园区夜班铃响：手采{1}配额上调至 {0} 倍。拒绝早睡是热爱大猫的具体表现。",
                ["NightEnd"] = "<color=#F5C97A>[富裕部]</color> 天亮了，手采配额回调至 1 倍；请勿留恋夜班，继续保持干劲。"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["NightStart"] = "<color=#F5C97A>[Министерство изобилия]</color> Гудок на ночную смену! Ручная добыча ×{0} ({1}). Отказ от сна — доказательство преданности Большому Коту.",
                ["NightEnd"] = "<color=#F5C97A>[Министерство изобилия]</color> Рассвет. Ручная добыча снова ×1. Не тоскуйте по ночной смене — трудовой энтузиазм предписано сохранить на прежнем уровне."
            };
            lang.RegisterMessages(ru, this, "ru");
        }

        private string FormatResources(string langCode)
        {
            bool chinese = langCode == "zh";
            bool russian = langCode == "ru";
            var names = new List<string>(settings.Shortnames.Count);
            for (int i = 0; i < settings.Shortnames.Count; i++)
            {
                string sn = settings.Shortnames[i];
                switch (sn)
                {
                    case "wood": names.Add(chinese ? "木头" : (russian ? "дерево" : "wood")); break;
                    case "stones": names.Add(chinese ? "石头" : (russian ? "камень" : "stone")); break;
                    case "metal.ore": names.Add(chinese ? "铁矿" : (russian ? "металлическая руда" : "metal")); break;
                    case "sulfur.ore": names.Add(chinese ? "硫磺矿" : (russian ? "серная руда" : "sulfur")); break;
                    default: names.Add(sn); break;
                }
            }
            return string.Join(chinese ? "/" : ", ", names);
        }

        private void AnnounceTransition(bool night)
        {
            string key = night ? "NightStart" : "NightEnd";
            string resZh = FormatResources("zh");
            string resRu = FormatResources("ru");
            string resEn = FormatResources("en");

            foreach (BasePlayer player in BasePlayer.activePlayerList)
            {
                if (player == null || !player.IsConnected || player.IsNpc)
                {
                    continue;
                }

                string language = lang.GetLanguage(player.UserIDString) ?? "en";
                bool isZh = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
                bool isRu = language.StartsWith("ru", StringComparison.OrdinalIgnoreCase);
                string res = isZh ? resZh : (isRu ? resRu : resEn);
                string fmt = lang.GetMessageByLanguage(key, this, isRu ? "ru" : language);
                SendReply(player, night ? string.Format(fmt, settings.NightMultiplier, res) : fmt);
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
