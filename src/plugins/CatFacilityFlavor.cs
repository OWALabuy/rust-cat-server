using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Libraries.Covalence;
using Oxide.Core.Plugins;
using Rust;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Cat Facility Flavor", "OWALabuy", "1.0.0")]
    [Description("Four Ministries join quotes, /quote, death broadcasts, and Linux terminal commands in Chinese, English and Russian.")]
    public class CatFacilityFlavor : RustPlugin
    {
        [PluginReference]
        private Plugin ZaoPills = null;

        [PluginReference]
        private Plugin NightGather = null;

        [PluginReference]
        private Plugin MonumentBeasts = null;

        #region Configuration

        private sealed class FlavorConfig
        {
            [JsonProperty("Enabled")]
            public bool Enabled = true;

            [JsonProperty("Join quotes")]
            public JoinQuotesConfig JoinQuotes = new JoinQuotesConfig();

            [JsonProperty("Death broadcasts")]
            public DeathBroadcastConfig DeathBroadcast = new DeathBroadcastConfig();

            [JsonProperty("First join broadcast")]
            public FirstJoinBroadcastConfig FirstJoinBroadcast = new FirstJoinBroadcastConfig();

            [JsonProperty("Geek commands")]
            public GeekCommandsConfig GeekCommands = new GeekCommandsConfig();
        }

        private sealed class FirstJoinBroadcastConfig
        {
            [JsonProperty("Enabled")]
            public bool Enabled = true;

            [JsonProperty("Message")]
            public QuoteEntry Message = MakeQuote(
                "友爱部", "Ministry of Love", "Министерство любви", ColorLove,
                "欢迎新居民 {name} 首次入园！老居民可适度投喂指路，严禁抢占其超市门口白羽鸡。",
                "Welcome first-time resident {name} to the Facility! Veterans may offer friendly guidance—hands off their Supermarket chicken.",
                "Добро пожаловать новому жителю {name}! Ветеранам разрешена посильная помощь, но бройлера у супермаркета не отбирать.");
        }

        private sealed class WelcomedStore
        {
            public HashSet<ulong> WelcomedIds = new HashSet<ulong>();
        }

        private sealed class QuoteEntry
        {
            [JsonProperty("TagZh")]
            public string TagZh = string.Empty;

            [JsonProperty("TagEn")]
            public string TagEn = string.Empty;

            [JsonProperty("TagRu")]
            public string TagRu = string.Empty;

            [JsonProperty("Color")]
            public string Color = "#F5C97A";

            [JsonProperty("Zh")]
            public string Zh = string.Empty;

            [JsonProperty("En")]
            public string En = string.Empty;

            [JsonProperty("Ru")]
            public string Ru = string.Empty;
        }

        private sealed class SudoEasterEgg
        {
            [JsonProperty("Match")]
            public string Match = string.Empty;

            [JsonProperty("TagZh")]
            public string TagZh = "友爱部 · sudo";

            [JsonProperty("TagEn")]
            public string TagEn = "Ministry of Love · sudo";

            [JsonProperty("TagRu")]
            public string TagRu = "Министерство любви · sudo";

            [JsonProperty("Color")]
            public string Color = "#E87A90";

            [JsonProperty("Zh")]
            public string Zh = string.Empty;

            [JsonProperty("En")]
            public string En = string.Empty;

            [JsonProperty("Ru")]
            public string Ru = string.Empty;
        }

        private sealed class JoinQuotesConfig
        {
            [JsonProperty("Enabled")]
            public bool Enabled = true;

            [JsonProperty("Send on connect")]
            public bool SendOnConnect = true;

            [JsonProperty("Connect delay seconds")]
            public float ConnectDelaySeconds = 3f;

            [JsonProperty("Quote command cooldown seconds")]
            public float QuoteCommandCooldownSeconds = 5f;

            [JsonProperty("Recent history size per player")]
            public int RecentHistorySize = 6;

            [JsonProperty("Quotes", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<QuoteEntry> Quotes = CreateDefaultQuotes();
        }

        private sealed class DeathBroadcastConfig
        {
            [JsonProperty("Enabled")]
            public bool Enabled = true;

            [JsonProperty("Per player cooldown seconds")]
            public float PerPlayerCooldownSeconds = 15f;

            [JsonProperty("Ignore disconnected sleepers")]
            public bool IgnoreSleepers = true;

            [JsonProperty("Minicopter dismount memory seconds")]
            public float MinicopterMemorySeconds = 6f;

            [JsonProperty("Categories", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public Dictionary<string, List<QuoteEntry>> Categories = CreateDefaultDeathCategories();
        }

        private sealed class GeekCommandsConfig
        {
            [JsonProperty("Enabled")]
            public bool Enabled = true;

            [JsonProperty("Cooldown seconds")]
            public float CooldownSeconds = 5f;

            [JsonProperty("Facility name Zh")]
            public string FacilityNameZh = "小猫咪生物科技园区";

            [JsonProperty("Facility name En")]
            public string FacilityNameEn = "CatServer Biotech Facility";

            [JsonProperty("Facility name Ru")]
            public string FacilityNameRu = "Биотехнологический комплекс «КотоСервер»";

            [JsonProperty("Host label Zh")]
            public string HostLabelZh = "2021 款笔记本 / 3M 家宽小水管";

            [JsonProperty("Host label En")]
            public string HostLabelEn = "2021 Laptop / 3Mbps Residential Uplink";

            [JsonProperty("Host label Ru")]
            public string HostLabelRu = "Ноутбук 2021 года / домашний канал 3 Мбит/с";

            [JsonProperty("OS label")]
            public string OsLabel = "CatOS 1984.4250 LTS (Linux x86_64)";

            [JsonProperty("Kernel label")]
            public string KernelLabel = "Rust + Carbon PVE Kernel";

            [JsonProperty("Sudo denied Zh")]
            public string SudoDeniedZh = "访客 {name} 不在园区 sudoers 列表中，此事已上报给大猫与友爱部。";

            [JsonProperty("Sudo denied En")]
            public string SudoDeniedEn = "{name} is not in the Facility sudoers file. This incident will be reported to Big Cat and the Ministry of Love.";

            [JsonProperty("Sudo denied Ru")]
            public string SudoDeniedRu = "Посетитель {name} не числится в файле sudoers комплекса. Об инциденте доложено Большому Коту и Министерству любви.";

            [JsonProperty("Sudo admin Zh")]
            public string SudoAdminZh = "root 大猫 {name} 您已掌握最高权限，请直接下达旨意，无需套娃。";

            [JsonProperty("Sudo admin En")]
            public string SudoAdminEn = "Root Big Cat {name}, you already hold supreme clearance. No need to sudo yourself.";

            [JsonProperty("Sudo admin Ru")]
            public string SudoAdminRu = "Большой Кот {name}, у вас уже есть права root. Приказывайте напрямую. Зачем вам sudo над самим собой?";

            [JsonProperty("Sudo easter eggs", ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<SudoEasterEgg> SudoEasterEggs = CreateDefaultSudoEggs();
        }

        private const string ColorLove = "#E87A90";
        private const string ColorPlenty = "#F5C97A";
        private const string ColorPeace = "#F28C52";
        private const string ColorTruth = "#7EC8E3";
        private const string ColorMotto = "#A8D8A8";

        private static List<QuoteEntry> CreateDefaultQuotes()
        {
            return new List<QuoteEntry>
            {
                // 友爱部 / Ministry of Love / Министерство любви (7)
                MakeQuote("友爱部", "Ministry of Love", "Министерство любви", ColorLove,
                    "怀疑大猫不爱你的居民，请自觉前往 101 号猫窝领取一颗亚硝酸钠，直到你发自内心爱上大猫为止。",
                    "Residents doubting Big Cat's affection must report to Catbox 101 for a sodium nitrite capsule until you genuinely love Big Cat.",
                    "Жителям, сомневающимся в любви Большого Кота, надлежит явиться за капсулой нитрита натрия в кошачью комнату № 101. Выход — по достижении взаимности."),
                MakeQuote("友爱部", "Ministry of Love", "Министерство любви", ColorLove,
                    "你在园区内的一切痛苦都是暂时的——尤其是服用了本部门特供碎玻璃之后。",
                    "All suffering within the Facility is temporary—especially after consuming our complimentary Broken Glass.",
                    "Любые страдания в комплексе временны — особенно после приёма нашего фирменного битого стекла."),
                MakeQuote("友爱部", "Ministry of Love", "Министерство любви", ColorLove,
                    "请微笑面对死亡，监控显示你刚才死得不够体面。",
                    "Please smile while dying. Surveillance shows your last death lacked dignity.",
                    "Умирая, улыбайтесь. Судя по записи с камер, в прошлый раз вы умерли недостаточно достойно."),
                MakeQuote("友爱部", "Ministry of Love", "Министерство любви", ColorLove,
                    "记住：没有不可替代的居民，只有按时刷新的资源点。",
                    "Remember: there are no irreplaceable residents—only respawning resource nodes.",
                    "Запомните: незаменимых жителей нет. Есть только залежи ресурсов, которые возрождаются по расписанию."),
                MakeQuote("友爱部", "Ministry of Love", "Министерство любви", ColorLove,
                    "把 502 胶水喝进肚子里修枪，充分体现了园区居民“先保资产、后保内脏”的崇高觉悟。",
                    "Drinking 502 Superglue to repair your rifle demonstrates our residents' noble ethos: assets first, organs second.",
                    "Пить клей 502 ради ремонта оружия — высшее проявление сознательности жителя. Сначала имущество, потом внутренние органы."),
                MakeQuote("友爱部", "Ministry of Love", "Министерство любви", ColorLove,
                    "蒙汗药消除了睡袋冷却，彻底消灭了居民在死亡后偷懒休息的恶劣风气。",
                    "Sleeping-bag cooldown removal has successfully eliminated the decadent habit of resting after death.",
                    "Снотворное отменило откат спальников и тем самым искоренило порочную привычку жителей отлёживаться после смерти."),
                MakeQuote("友爱部", "Ministry of Love", "Министерство любви", ColorLove,
                    "抽华子原地僵直 4 秒不是副作用，是园区强制安排的带薪静默反思时间。",
                    "The 4-second cigarette stun is not a side effect—it is mandatory paid silent reflection.",
                    "Четыре секунды оцепенения после затяжки «Хуацзы» — не побочный эффект. Это обязательный оплачиваемый перерыв на молчаливую самокритику."),

                // 富裕部 / Ministry of Plenty / Министерство изобилия (7)
                MakeQuote("富裕部", "Ministry of Plenty", "Министерство изобилия", ColorPlenty,
                    "经统计，全体居民人均身家 50 万猫币（注：含大猫本喵账户）。感觉贫穷系个人情绪管理失当。",
                    "Statistics confirm an average wealth of 500,000 Cat Coins per resident (including Big Cat's vault). Feeling poor is a personal attitude failure.",
                    "В среднем на жителя приходится 500 000 Котокоинов (с учётом личного счёта Большого Кота). Ощущение бедности свидетельствует о неумении управлять эмоциями."),
                MakeQuote("富裕部", "Ministry of Plenty", "Министерство изобилия", ColorPlenty,
                    "本部门高度关切你的仓库负重与精神内耗，已于每十四天为你贴心安排免费的全家产焚烧服务，助你轻装上阵。",
                    "Out of deep concern for your storage clutter and mental burden, we provide complimentary total asset incineration every two weeks.",
                    "Заботясь о свободном месте на вашем складе и о вашем душевном покое, мы раз в две недели бесплатно сжигаем всё ваше имущество."),
                MakeQuote("富裕部", "Ministry of Plenty", "Министерство изобилия", ColorPlenty,
                    "努力刨桶，明天大猫就能换一台更好的服务器。",
                    "Keep hitting barrels—tomorrow, Big Cat gets a nicer server.",
                    "Бейте бочки усерднее — и завтра Большой Кот сможет купить себе сервер получше."),
                MakeQuote("富裕部", "Ministry of Plenty", "Министерство изобилия", ColorPlenty,
                    "债务可以留到下个档期，但你的房子不行。",
                    "Your debt carries over to next wipe. Your base does not.",
                    "Долги переходят на следующий вайп. Ваша база — нет."),
                MakeQuote("富裕部", "Ministry of Plenty", "Министерство изобилия", ColorPlenty,
                    "你囤了十四天却舍不得打的十万硫磺，已由富裕部追授为“本档最忠诚陪葬品”。",
                    "The 100,000 sulfur you hoarded for two weeks without firing has been posthumously honored as \"Most Loyal Grave Goods.\"",
                    "Ваш запас серы (100 000 ед.), который вы две недели копили и так и не решились потратить, посмертно удостоен звания «Самый верный спутник покойного за этот вайп»."),
                MakeQuote("富裕部", "Ministry of Plenty", "Министерство изобилия", ColorPlenty,
                    "同层一键连收大麻农场是重大人道主义进步——它让你腾出右手去按鼠标左键刨更多桶。",
                    "One-click floor harvesting is a humanitarian milestone: it frees your hands to hit even more barrels.",
                    "Сбор всей конопли на этаже в один клик — торжество гуманизма. Правая рука наконец свободна: можно жать левую кнопку мыши и бить ещё больше бочек."),
                MakeQuote("富裕部", "Ministry of Plenty", "Министерство изобилия", ColorPlenty,
                    "园区坚持零充值、零 VIP，确保每一位居民都能在绝对公平的起点上一起当免费苦力。",
                    "Zero pay-to-win and zero paid VIP ensure every resident starts as an unpaid laborer on a level playing field.",
                    "Ни доната, ни VIP за реальные деньги. Комплекс гарантирует всем жителям абсолютно равные условия для неоплачиваемого труда."),

                // 和平部 / Ministry of Peace / Министерство мира (6)
                MakeQuote("和平部", "Ministry of Peace", "Министерство мира", ColorPeace,
                    "他们没有被击毙，他们只是在 20 倍 M249 的诚挚劝导下，自愿放弃了呼吸权。",
                    "They were not killed; they voluntarily surrendered their breathing privileges after sincere persuasion from a 20x M249.",
                    "Их не убили. Вняв убедительным доводам M249 ×20, они добровольно отказались от права дышать."),
                MakeQuote("和平部", "Ministry of Peace", "Министерство мира", ColorPeace,
                    "PVE 的意思是：请安静地被环境殴打，不要互相抢着挨打。",
                    "PVE means: please get beaten by the environment in an orderly fashion, without fighting over whose turn it is.",
                    "PvE означает: получать тумаки от окружающей среды тихо, в порядке живой очереди. За право быть избитым не драться."),
                MakeQuote("和平部", "Ministry of Peace", "Министерство мира", ColorPeace,
                    "火力不足恐惧症患者，请向和平部提交 130 把大菠萝以证明你的和平诚意。",
                    "Residents suffering from chronic firepower anxiety may submit 130 M249s to Minipax as proof of peaceful intent.",
                    "Всем, кто боится нехватки огневой мощи, надлежит сдать в Министерство мира 130 пулемётов M249 в подтверждение мирных намерений."),
                MakeQuote("和平部", "Ministry of Peace", "Министерство мира", ColorPeace,
                    "油井上的科学家全副武装，纯粹是因为他们生性腼腆，不喜欢未经预约的掏心交流。",
                    "Oil Rig Scientists are heavily armed solely because they are shy and dislike unscheduled heart-to-heart (mostly heart-out) talks.",
                    "Учёные на нефтевышке вооружены до зубов исключительно из застенчивости. Задушевные беседы с извлечением сердца — только по записи."),
                MakeQuote("和平部", "Ministry of Peace", "Министерство мира", ColorPeace,
                    "本服绝不允许玩家互伤——打哭你的权力，只能由大猫雇佣的正规 NPC 垄断。",
                    "PvP is strictly forbidden: the monopoly on making you cry belongs exclusively to licensed Facility NPCs.",
                    "PvP запрещено. Исключительное право доводить вас до слёз закреплено за штатными NPC Большого Кота."),
                MakeQuote("和平部", "Ministry of Peace", "Министерство мира", ColorPeace,
                    "如果四档召唤坦克把你送回了睡袋，请不要气馁，这证明你的门票买得物超所值。",
                    "If a Tier-4 Bradley sends you back to your sleeping bag, take heart—your ticket delivered maximum value.",
                    "Если вызванный вами Брэдли 4-го уровня отправил вас на спальник, не унывайте. Билет окупился сполна."),

                // 真理部 / Ministry of Truth / Министерство правды (8)
                MakeQuote("真理部", "Ministry of Truth", "Министерство правды", ColorTruth,
                    "上个档期从未存在过。任何声称自己昨天还住在豪华大别墅的居民，均按思想罪处理。",
                    "Last wipe never existed. Residents claiming they owned a compound yesterday will be reported for thoughtcrime.",
                    "Прошлого вайпа никогда не существовало. Заявление «Ещё вчера я жил в особняке» квалифицируется как мыслепреступление."),
                MakeQuote("真理部", "Ministry of Truth", "Министерство правды", ColorTruth,
                    "你的尸体已由清洁部移入记忆洞。从此刻起，你从未死过，只是以一种更安静的形式继续热爱园区。",
                    "Your corpse has been filed into the memory hole. From this moment on, you never died—you merely continue loving the Facility in a quieter form.",
                    "Служба уборки отправила ваш труп в дыру памяти. С этой минуты вы никогда не умирали. Вы просто стали любить комплекс тише."),
                MakeQuote("真理部", "Ministry of Truth", "Министерство правды", ColorTruth,
                    "本服不存在非酋。如果连抽十次都是废品，请检讨自己对大猫的信仰是否掺了杂质。",
                    "Bad RNG does not exist here. Ten trash rolls in a row simply indicate impurities in your devotion to Big Cat.",
                    "Неудачников у нас нет. Десять раз подряд выпал хлам? Проверьте свою веру в Большого Кота на наличие посторонних примесей."),
                MakeQuote("真理部", "Ministry of Truth", "Министерство правды", ColorTruth,
                    "你没有卡顿，是你的大脑帧率跟不上大猫的意志。",
                    "You are not lagging; your brain's framerate simply fails to keep up with Big Cat's will.",
                    "У вас не лагает — просто частота кадров вашего мозга не поспевает за волей Большого Кота."),
                MakeQuote("真理部", "Ministry of Truth", "Министерство правды", ColorTruth,
                    "本周死亡人数：0（注：死掉的会自动取消居民身份）。",
                    "Deaths this week: 0 (Note: deceased residents automatically lose residency status).",
                    "За неделю погибло жителей: 0. Примечание: погибшие автоматически лишаются статуса жителя."),
                MakeQuote("真理部", "Ministry of Truth", "Министерство правды", ColorTruth,
                    "在 /stats 在线时长榜排第一的居民，已荣获“本周最缺乏现实社交证明”荣誉证书。",
                    "The #1 resident on /stats playtime has been awarded our \"Certified Grass-Avoidance\" diploma.",
                    "Лидер /stats по времени в игре награждён почётной грамотой «За наименьшее число контактов с внешним миром за неделю»."),
                MakeQuote("真理部", "Ministry of Truth", "Министерство правды", ColorTruth,
                    "投票跳过黑夜不是民主胜利，是少数夜班矿工被多数早睡叛徒合法背刺的历史见证。",
                    "Voting to skip night is not democracy—it is legal betrayal of night-shift 5x miners by early-bedtime traitors.",
                    "Голосование за пропуск ночи — не торжество демократии, а узаконенный удар в спину горстке шахтёров ночной смены со стороны сонного большинства."),
                MakeQuote("真理部", "Ministry of Truth", "Министерство правды", ColorTruth,
                    "如果你发现任何 Bug，请立即忘记它；在修复公告发布之前，它都是大猫精心设计的隐藏机制。",
                    "If you encounter a bug, forget it immediately. Until patched, it is an undocumented feature crafted by Big Cat.",
                    "Нашли баг? Немедленно забудьте о нём. До объявления об исправлении это тщательно продуманная скрытая механика Большого Кота."),

                // 园区反鸡汤格言 / Facility Motto / Девиз комплекса (10)
                MakeQuote("园区格言", "Facility Motto", "Девиз комплекса", ColorMotto,
                    "打不死我的，通常会换个弹匣往死里打我。",
                    "What doesn't kill you usually reloads and tries harder.",
                    "То, что тебя не убивает, обычно перезаряжается и пробует снова."),
                MakeQuote("园区格言", "Facility Motto", "Девиз комплекса", ColorMotto,
                    "在哪里跌倒，就在哪里多拍两个睡袋，方便下次摔得更顺手。",
                    "Where you fall down, place two extra sleeping bags so you can fall down faster.",
                    "Где упал, там и поставь ещё пару спальников. В следующий раз падать будет сподручнее."),
                MakeQuote("园区格言", "Facility Motto", "Девиз комплекса", ColorMotto,
                    "时间会治愈一切伤痛；治不好的，双周清档也能一键物理格式化。",
                    "Time heals all wounds. Whatever it misses, the biweekly wipe will format cleanly.",
                    "Время лечит всё. Тех, кому не помогло, раз в две недели форматирует вайп."),
                MakeQuote("园区格言", "Facility Motto", "Девиз комплекса", ColorMotto,
                    "早睡早起身体好，但熬到天黑采集有 5 倍。",
                    "Early to bed, early to rise makes you healthy—and misses the 5x night gather.",
                    "Кто рано ложится, тот здоров. Кто не ложится, тот фармит ×5."),
                MakeQuote("园区格言", "Facility Motto", "Девиз комплекса", ColorMotto,
                    "当你觉得自己已经跌到谷底时别灰心——下面还有水下实验室和重装科学家。",
                    "When you feel like you've hit rock bottom, chin up—Underwater Labs and Heavy Scientists go even deeper.",
                    "Думаешь, ты на самом дне? Не унывай. Ниже ещё подводная лаборатория и тяжёлые учёные."),
                MakeQuote("园区格言", "Facility Motto", "Девиз комплекса", ColorMotto,
                    "只要你肯吃苦，就会有吃不完的苦——以及吃不完的吃枣药丸。",
                    "Hard work always pays off—mostly in the form of more work and questionable pills.",
                    "Упорный труд всегда окупается — в основном новой работой и сомнительными пилюлями."),
                MakeQuote("园区格言", "Facility Motto", "Девиз комплекса", ColorMotto,
                    "办法总比困难多；如果还是打不过，说明火箭弹带得还不够多。",
                    "There's always a solution—and if there isn't, you didn't bring enough rockets.",
                    "Выход есть всегда — а если не получается, значит, вы взяли мало ракет."),
                MakeQuote("园区格言", "Facility Motto", "Девиз комплекса", ColorMotto,
                    "条条大路通罗马，但你连家门口那段公路的桶都还没刨完。",
                    "All roads lead to Rome, yet you're still breaking barrels outside your own front door.",
                    "Все дороги ведут в Рим, а ты ещё и бочки у дома не добил."),
                MakeQuote("园区格言", "Facility Motto", "Девиз комплекса", ColorMotto,
                    "钱不是万能的，但 30,000 猫币加 130 把普通大菠萝真的能换一把 20 倍。",
                    "Money can't buy happiness, but 30,000 Cat Coins and 130 M249s can definitely buy a 20x M249.",
                    "Не в деньгах счастье. Зато за 30 000 Котокоинов и 130 обычных M249 свой пулемёт можно улучшить до ×20."),
                MakeQuote("园区格言", "Facility Motto", "Девиз комплекса", ColorMotto,
                    "塞翁失马焉知非福，但你开小飞机撞上电线杆的时候，确实纯属倒霉。",
                    "Every cloud has a silver lining—except the power pole your Minicopter just hugged.",
                    "Нет худа без добра — кроме столба ЛЭП, который только что обнял ваш миникоптер.")
            };
        }

        private static Dictionary<string, List<QuoteEntry>> CreateDefaultDeathCategories()
        {
            return new Dictionary<string, List<QuoteEntry>>(StringComparer.OrdinalIgnoreCase)
            {
                ["suicide"] = new List<QuoteEntry>
                {
                    MakeQuote("友爱部", "Ministry of Love", "Министерство любви", ColorLove,
                        "访客 {name} 试图通过原地注销逃避今日排班，已由睡袋终端驳回并强制返岗。",
                        "Resident {name} attempted to skip today's shift via self-deletion. Denied by Sleeping Bag Terminal; reassigned to duty.",
                        "Посетитель {name} попытался прогулять смену путём самоустранения. Терминал спальника отклонил заявку и принудительно вернул заявителя на работу."),
                    MakeQuote("富裕部", "Ministry of Plenty", "Министерство изобилия", ColorPlenty,
                        "访客 {name} 采用 1 秒肉体折旧替代 3 分钟步行通勤，获评本班次降本增效标兵。",
                        "Resident {name} replaced a 3-minute walk with 1-second chassis liquidation—commended for commute optimization.",
                        "Посетитель {name} заменил три минуты ходьбы до работы одной секундой амортизации тела. Присвоено звание «Передовик смены по снижению издержек»."),
                    MakeQuote("真理部", "Ministry of Truth", "Министерство правды", ColorTruth,
                        "经核实，访客 {name} 从未自杀，仅按计划将旧载体移入记忆洞并完成无痛换壳。",
                        "Records confirm Resident {name} never died—merely filed their old chassis into the memory hole for a scheduled swap.",
                        "Архивы подтверждают: посетитель {name} не совершал самоубийства. Прежняя оболочка сдана в дыру памяти. Плановая замена прошла безболезненно.")
                },
                ["zao_sodium"] = new List<QuoteEntry>
                {
                    MakeQuote("友爱部", "Ministry of Love", "Министерство любви", ColorLove,
                        "访客 {name} 自觉服用 101 号特供亚硝酸钠，思想觉悟显著提升，现已满食水返岗。",
                        "Resident {name} voluntarily took Catbox 101 Sodium Nitrite, raised morale, and returned to duty fully fed.",
                        "Посетитель {name} добровольно принял нитрит натрия из спецпайка комнаты № 101 и вернулся на смену. Голод и жажда утолены, сознательность повышена.")
                },
                ["zao_glass"] = new List<QuoteEntry>
                {
                    MakeQuote("友爱部", "Ministry of Love", "Министерство любви", ColorLove,
                        "访客 {name} 咽下特供碎玻璃并完整保留了血线，充分践行“先保状态、后保食道”的园区精神。",
                        "Resident {name} swallowed complimentary Broken Glass while preserving full vitals—stats first, esophagus second.",
                        "Посетитель {name} проглотил фирменное битое стекло, сохранив все очки здоровья. Завет комплекса соблюдён: сначала показатели, потом пищевод.")
                },
                ["minicopter"] = new List<QuoteEntry>
                {
                    MakeQuote("真理部", "Ministry of Truth", "Министерство правды", ColorTruth,
                        "访客 {name} 驾驶随身小飞机完成垂直硬着陆。经测绘，电线杆与死亡保物包均情绪稳定。",
                        "Resident {name} achieved vertical lithobraking via Pocket Minicopter. Both the power pole and Keep-Inventory remain stable.",
                        "Посетитель {name} совершил жёсткую вертикальную посадку на личном миникоптере. По данным замеров, столб ЛЭП и сохранённый лут эмоционально стабильны.")
                },
                ["fall"] = new List<QuoteEntry>
                {
                    MakeQuote("真理部", "Ministry of Truth", "Министерство правды", ColorTruth,
                        "访客 {name} 亲身核验了全岛重力参数，结果符合大猫预期；旧躯体已由清洁部妥善折叠。",
                        "Resident {name} field-verified island gravity—results match Big Cat's specs; previous chassis neatly folded by Sanitation.",
                        "Посетитель {name} лично проверил силу тяжести на острове. Результаты соответствуют нормам Большого Кота. Прежнее тело аккуратно сложено Службой уборки.")
                },
                ["animal"] = new List<QuoteEntry>
                {
                    MakeQuote("友爱部", "Ministry of Love", "Министерство любви", ColorLove,
                        "访客 {name} 积极响应跨物种亲善号召，已自愿成为本地野生动物的温热口粮。",
                        "Resident {name} championed interspecies harmony by volunteering as a warm meal for local wildlife.",
                        "Посетитель {name} поддержал курс на межвидовую дружбу, добровольно став тёплым обедом для местной фауны."),
                    MakeQuote("富裕部", "Ministry of Plenty", "Министерство изобилия", ColorPlenty,
                        "喜讯：在访客 {name} 的无私投喂下，本岛肉食动物营养达标率提升至 100%。",
                        "Good news: thanks to Resident {name}'s selfless donation, local predator nutrition targets have reached 100%.",
                        "Радостная весть! Благодаря самоотверженности посетителя {name} план по кормлению местных хищников выполнен на 100%.")
                },
                ["scientist"] = new List<QuoteEntry>
                {
                    MakeQuote("和平部", "Ministry of Peace", "Министерство мира", ColorPeace,
                        "访客 {name} 在与园区武装科学家的深度交流中，自愿放弃了继续呼吸的权利。",
                        "Following an intensive exchange with armed Facility Scientists, Resident {name} voluntarily surrendered breathing privileges.",
                        "После обстоятельной беседы с вооружёнными учёными комплекса посетитель {name} добровольно отказался от права дышать.")
                },
                ["heavy_ordnance"] = new List<QuoteEntry>
                {
                    MakeQuote("和平部", "Ministry of Peace", "Министерство мира", ColorPeace,
                        "访客 {name} 被大猫雇佣的正规重火力礼貌护送回睡袋，充分证明本服门票物超所值。",
                        "Resident {name} was politely escorted back to their sleeping bag by licensed heavy ordnance—your admission fee hard at work.",
                        "Штатная тяжёлая артиллерия Большого Кота вежливо сопроводила посетителя {name} до спальника. Билет окупился сполна.")
                },
                ["drowning"] = new List<QuoteEntry>
                {
                    MakeQuote("真理部", "Ministry of Truth", "Министерство правды", ColorTruth,
                        "访客 {name} 未携带液态氧便主动转入深海静默模式，海事局对其潜水决心予以通报表扬。",
                        "Without Liquid Oxygen, Resident {name} entered voluntary deep-sea silent mode. Maritime Bureau commends their resolve.",
                        "Посетитель {name} без жидкого кислорода добровольно перешёл в режим глубоководного радиомолчания. Морское ведомство объявляет благодарность за решимость.")
                },
                ["radiation"] = new List<QuoteEntry>
                {
                    MakeQuote("友爱部", "Ministry of Love", "Министерство любви", ColorLove,
                        "访客 {name} 吸收了超额园区正能量（辐射），现已发光发热并退回睡袋冷却。",
                        "Resident {name} absorbed excess Facility positivity (radiation) and has been returned to their sleeping bag to cool down.",
                        "Посетитель {name} перевыполнил норму по усвоению положительной энергии комплекса (радиации), засветился от счастья и был направлен остывать в спальник.")
                },
                ["explosion_fire"] = new List<QuoteEntry>
                {
                    MakeQuote("和平部", "Ministry of Peace", "Министерство мира", ColorPeace,
                        "访客 {name} 在近距离质检爆炸物时过于投入，现场已完成无害化气化处理。",
                        "Resident {name} showed excessive enthusiasm during close-range ordnance QA; harmless vaporization complete.",
                        "Посетитель {name} проявил чрезмерное рвение при проверке качества взрывчатки с близкого расстояния. Экологически чистое испарение завершено на месте.")
                },
                ["fire_burn"] = new List<QuoteEntry>
                {
                    MakeQuote("富裕部", "Ministry of Plenty", "Министерство изобилия", ColorPlenty,
                        "访客 {name} 试图用肉身测试园区明火热值，现已焦香出炉并退回睡袋。",
                        "Resident {name} volunteered to calibrate open-flame BTU output in person and has been returned crisp to their sleeping bag.",
                        "Посетитель {name} лично проверил теплоотдачу открытого огня, прожарился до хрустящей корочки и отправлен остывать в спальник.")
                },
                ["cold_heat"] = new List<QuoteEntry>
                {
                    MakeQuote("富裕部", "Ministry of Plenty", "Министерство изобилия", ColorPlenty,
                        "访客 {name} 以实际行动响应园区节能号召，拒绝生火取暖，现已进入低温休眠。",
                        "Supporting Facility energy savings, Resident {name} declined heating and entered voluntary cryosleep.",
                        "Посетитель {name} откликнулся на призыв экономить энергию, отказался разводить костёр и перешёл в режим криосна.")
                },
                ["fallback"] = new List<QuoteEntry>
                {
                    MakeQuote("真理部", "Ministry of Truth", "Министерство правды", ColorTruth,
                        "访客 {name} 的旧躯体已移入记忆洞。请放心，本周园区死亡人数依然为 0。",
                        "Resident {name}'s previous chassis has been filed into the memory hole. Weekly Facility deaths remain at 0.",
                        "Прежняя оболочка посетителя {name} отправлена в дыру памяти. Число погибших в комплексе за неделю по-прежнему равно нулю.")
                }
            };
        }

        private static List<SudoEasterEgg> CreateDefaultSudoEggs()
        {
            return new List<SudoEasterEgg>
            {
                new SudoEasterEgg
                {
                    Match = "rm -rf",
                    TagZh = "富裕部 · sudo",
                    TagEn = "Ministry of Plenty · sudo",
                    TagRu = "Министерство изобилия · sudo",
                    Color = ColorPlenty,
                    Zh = "检测到访客 {name} 试图对全岛提前执行物理格式化。富裕部提醒：请耐心等待双周清档，切勿抢跑。",
                    En = "Unauthorized early wipe attempt by {name}. Ministry of Plenty reminds you to wait for the scheduled biweekly format.",
                    Ru = "Посетитель {name} попытался отформатировать весь остров досрочно. Министерство изобилия напоминает: вайп проводится раз в две недели. Не опережайте график."
                },
                new SudoEasterEgg
                {
                    Match = "reboot",
                    TagZh = "真理部 · sudo",
                    TagEn = "Ministry of Truth · sudo",
                    TagRu = "Министерство правды · sudo",
                    Color = ColorTruth,
                    Zh = "机房断电与重启权限由小猫咪爪子独占，访客 {name} 无权插手。",
                    En = "Power-button privileges belong exclusively to the server cat's paws, {name}.",
                    Ru = "Право нажимать кнопку перезагрузки принадлежит исключительно лапкам серверного кота, {name}."
                },
                new SudoEasterEgg
                {
                    Match = "shutdown",
                    TagZh = "真理部 · sudo",
                    TagEn = "Ministry of Truth · sudo",
                    TagRu = "Министерство правды · sudo",
                    Color = ColorTruth,
                    Zh = "机房断电与关机权限由小猫咪爪子独占，访客 {name} 无权插手。",
                    En = "Shutdown privileges belong exclusively to the server cat's paws, {name}.",
                    Ru = "Право отключать сервер принадлежит исключительно лапкам серверного кота, {name}."
                },
                new SudoEasterEgg
                {
                    Match = "poweroff",
                    TagZh = "真理部 · sudo",
                    TagEn = "Ministry of Truth · sudo",
                    TagRu = "Министерство правды · sudo",
                    Color = ColorTruth,
                    Zh = "机房断电权限由小猫咪爪子独占，访客 {name} 无权插手。",
                    En = "Power-off privileges belong exclusively to the server cat's paws, {name}.",
                    Ru = "Право обесточивать серверную принадлежит исключительно лапкам серверного кота, {name}."
                },
                new SudoEasterEgg
                {
                    Match = "sandwich",
                    TagZh = "富裕部 · sudo",
                    TagEn = "Ministry of Plenty · sudo",
                    TagRu = "Министерство изобилия · sudo",
                    Color = ColorPlenty,
                    Zh = "拒绝。请访客 {name} 自行前往食堂领取南瓜，或联系生命科学部试用吃枣药丸。",
                    En = "Denied. Resident {name}, report to the canteen for a pumpkin—or hit the Mixing Table for Chemical Bliss.",
                    Ru = "Отказано. Посетитель {name}, за тыквой обратитесь в столовую, за пробной порцией пилюль «Химический рай» — в Отдел биологических наук."
                },
                new SudoEasterEgg
                {
                    Match = "su",
                    TagZh = "友爱部 · sudo",
                    TagEn = "Ministry of Love · sudo",
                    TagRu = "Министерство любви · sudo",
                    Color = ColorLove,
                    Zh = "访客 {name} 的提权申请已转发至 101 号猫窝审核，预计排队时间：本档结束。",
                    En = "Privilege escalation request from {name} forwarded to Catbox 101. Estimated queue time: end of wipe.",
                    Ru = "Заявка посетителя {name} на повышение прав передана на рассмотрение в кошачью комнату № 101. Расчётное время ожидания — до конца вайпа."
                },
                new SudoEasterEgg
                {
                    Match = "apt",
                    TagZh = "真理部 · sudo",
                    TagEn = "Ministry of Truth · sudo",
                    TagRu = "Министерство правды · sudo",
                    Color = ColorTruth,
                    Zh = "园区 3M 家宽小水管负载已满，软件包更新已推迟至下个世纪。",
                    En = "3 Mbps residential uplink saturated; package updates postponed to the next century.",
                    Ru = "Домашний канал 3 Мбит/с забит под завязку. Обновление пакетов отложено до следующего века."
                },
                new SudoEasterEgg
                {
                    Match = "pacman",
                    TagZh = "真理部 · sudo",
                    TagEn = "Ministry of Truth · sudo",
                    TagRu = "Министерство правды · sudo",
                    Color = ColorTruth,
                    Zh = "园区 3M 家宽小水管负载已满，滚挂风险已由真理部提前扼杀。",
                    En = "3 Mbps residential uplink saturated; rolling-release breakage prevented by the Ministry of Truth.",
                    Ru = "Домашний канал 3 Мбит/с забит под завязку. Министерство правды заблаговременно предотвратило поломку системы при очередном обновлении."
                }
            };
        }

        private static QuoteEntry MakeQuote(string tagZh, string tagEn, string tagRu, string color, string zh, string en, string ru)
        {
            return new QuoteEntry
            {
                TagZh = tagZh,
                TagEn = tagEn,
                TagRu = tagRu,
                Color = color,
                Zh = zh,
                En = en,
                Ru = ru
            };
        }

        #endregion

        #region Runtime State

        private const string WelcomedDataFile = "CatFacilityFlavor_Welcomed";

        private FlavorConfig settings;
        private WelcomedStore welcomedStore = new WelcomedStore();
        private bool welcomedLoadFailed;
        private bool welcomedDirty;
        private readonly Dictionary<ulong, Timer> connectTimers = new Dictionary<ulong, Timer>();
        private readonly Dictionary<ulong, Queue<int>> recentQuotes = new Dictionary<ulong, Queue<int>>();
        private readonly Dictionary<ulong, float> lastQuoteCommandAt = new Dictionary<ulong, float>();
        private readonly Dictionary<ulong, float> lastGeekCommandAt = new Dictionary<ulong, float>();
        private readonly Dictionary<ulong, float> lastDeathBroadcastAt = new Dictionary<ulong, float>();
        private readonly Dictionary<ulong, float> lastMiniDismountAt = new Dictionary<ulong, float>();
        private readonly Dictionary<string, int> lastDeathIndexByCategory = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        private float hostStatsCachedAt = -999f;
        private double cachedHostUptimeSeconds = -1d;
        private string cachedLoadAvg = "n/a";

        #endregion

        #region Lifecycle

        protected override void LoadDefaultConfig()
        {
            settings = new FlavorConfig();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<FlavorConfig>() ?? new FlavorConfig();
                SanitizeConfig(settings);
            }
            catch (Exception ex)
            {
                PrintError("Invalid CatFacilityFlavor config: " + ex.Message);
                settings = new FlavorConfig { Enabled = false };
            }
        }

        protected override void SaveConfig() => Config.WriteObject(settings, true);

        private static void SanitizeConfig(FlavorConfig cfg)
        {
            cfg.JoinQuotes ??= new JoinQuotesConfig();
            cfg.JoinQuotes.ConnectDelaySeconds = Mathf.Clamp(cfg.JoinQuotes.ConnectDelaySeconds, 0.5f, 30f);
            cfg.JoinQuotes.QuoteCommandCooldownSeconds = Mathf.Clamp(cfg.JoinQuotes.QuoteCommandCooldownSeconds, 0f, 300f);
            cfg.JoinQuotes.RecentHistorySize = Mathf.Clamp(cfg.JoinQuotes.RecentHistorySize, 0, 50);
            cfg.JoinQuotes.Quotes ??= new List<QuoteEntry>();

            cfg.DeathBroadcast ??= new DeathBroadcastConfig();
            cfg.DeathBroadcast.PerPlayerCooldownSeconds = Mathf.Clamp(cfg.DeathBroadcast.PerPlayerCooldownSeconds, 0f, 600f);
            cfg.DeathBroadcast.MinicopterMemorySeconds = Mathf.Clamp(cfg.DeathBroadcast.MinicopterMemorySeconds, 0f, 30f);
            cfg.DeathBroadcast.Categories ??= new Dictionary<string, List<QuoteEntry>>(StringComparer.OrdinalIgnoreCase);
            if (!cfg.DeathBroadcast.Categories.ContainsKey("fire_burn"))
            {
                var defaults = CreateDefaultDeathCategories();
                if (defaults.TryGetValue("fire_burn", out List<QuoteEntry> burnDefaults))
                {
                    cfg.DeathBroadcast.Categories["fire_burn"] = burnDefaults;
                }
            }

            cfg.FirstJoinBroadcast ??= new FirstJoinBroadcastConfig();
            if (cfg.FirstJoinBroadcast.Message == null)
            {
                cfg.FirstJoinBroadcast.Message = new FirstJoinBroadcastConfig().Message;
            }

            cfg.GeekCommands ??= new GeekCommandsConfig();
            cfg.GeekCommands.CooldownSeconds = Mathf.Clamp(cfg.GeekCommands.CooldownSeconds, 0f, 300f);
            cfg.GeekCommands.SudoEasterEggs ??= new List<SudoEasterEgg>();
        }

        private void OnServerInitialized()
        {
            LoadWelcomedStore();
        }

        private void OnServerSave()
        {
            SaveWelcomedStore();
        }

        private void LoadWelcomedStore()
        {
            welcomedLoadFailed = false;
            welcomedDirty = false;
            if (Interface.Oxide.DataFileSystem.ExistsDatafile(WelcomedDataFile))
            {
                try
                {
                    WelcomedStore loaded = Interface.Oxide.DataFileSystem.ReadObject<WelcomedStore>(WelcomedDataFile);
                    if (loaded == null)
                    {
                        welcomedLoadFailed = true;
                        welcomedStore = new WelcomedStore();
                        PrintError("CatFacilityFlavor_Welcomed.json deserialized to null; write-back locked to protect original save.");
                        return;
                    }
                    loaded.WelcomedIds ??= new HashSet<ulong>();
                    welcomedStore = loaded;
                    return;
                }
                catch (Exception ex)
                {
                    welcomedLoadFailed = true;
                    welcomedStore = new WelcomedStore();
                    PrintError("Failed reading CatFacilityFlavor_Welcomed.json; write-back locked: " + ex.Message);
                    return;
                }
            }

            // First-time initialization: pre-seed all historical players so veterans are never announced as brand-new.
            welcomedStore = new WelcomedStore();
            if (covalence?.Players?.All != null)
            {
                foreach (IPlayer ip in covalence.Players.All)
                {
                    if (ip != null && ulong.TryParse(ip.Id, out ulong sid) && sid.IsSteamId())
                    {
                        welcomedStore.WelcomedIds.Add(sid);
                    }
                }
            }
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (IsRealPlayer(p)) welcomedStore.WelcomedIds.Add(p.userID);
            }
            foreach (BasePlayer p in BasePlayer.sleepingPlayerList)
            {
                if (IsRealPlayer(p)) welcomedStore.WelcomedIds.Add(p.userID);
            }

            welcomedDirty = true;
            SaveWelcomedStore();
            Puts($"Seeded {welcomedStore.WelcomedIds.Count} existing residents for first-join welcome tracking.");
        }

        private void SaveWelcomedStore()
        {
            if (welcomedLoadFailed || !welcomedDirty || welcomedStore == null)
            {
                return;
            }
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(WelcomedDataFile, welcomedStore);
                welcomedDirty = false;
            }
            catch (Exception ex)
            {
                PrintError("Failed saving CatFacilityFlavor_Welcomed.json: " + ex.Message);
            }
        }

        private void TryBroadcastFirstJoin(BasePlayer player)
        {
            if (!settings.Enabled || settings.FirstJoinBroadcast == null || !settings.FirstJoinBroadcast.Enabled)
            {
                return;
            }
            if (welcomedLoadFailed || !IsRealPlayer(player) || !player.IsConnected)
            {
                return;
            }
            if (!welcomedStore.WelcomedIds.Add(player.userID))
            {
                return;
            }

            welcomedDirty = true;
            SaveWelcomedStore();

            QuoteEntry entry = settings.FirstJoinBroadcast.Message;
            if (entry == null)
            {
                return;
            }

            string safeName = SanitizeDisplayName(player.displayName);
            string msgZh = FormatTaggedLine(entry, ClientLang.Zh, safeName);
            string msgEn = FormatTaggedLine(entry, ClientLang.En, safeName);
            string msgRu = FormatTaggedLine(entry, ClientLang.Ru, safeName);

            foreach (BasePlayer recipient in BasePlayer.activePlayerList)
            {
                if (recipient == null || !recipient.IsConnected || recipient.IsNpc)
                {
                    continue;
                }
                ClientLang recipientLang = GetClientLang(recipient);
                string line = recipientLang == ClientLang.Zh
                    ? msgZh
                    : (recipientLang == ClientLang.Ru ? msgRu : msgEn);
                if (!string.IsNullOrEmpty(line))
                {
                    SendReply(recipient, line);
                }
            }
        }

        private void Unload()
        {
            try
            {
                SaveWelcomedStore();
            }
            finally
            {
                foreach (var pair in connectTimers)
                {
                    pair.Value?.Destroy();
                }

                connectTimers.Clear();
                recentQuotes.Clear();
                lastQuoteCommandAt.Clear();
                lastGeekCommandAt.Clear();
                lastDeathBroadcastAt.Clear();
                lastMiniDismountAt.Clear();
                lastDeathIndexByCategory.Clear();
            }
        }

        #endregion

        #region Join Quote & /quote

        private void OnPlayerConnected(BasePlayer player)
        {
            if (!settings.Enabled || !settings.JoinQuotes.Enabled || !settings.JoinQuotes.SendOnConnect)
            {
                return;
            }

            if (!IsRealPlayer(player) || !player.IsConnected)
            {
                return;
            }

            ScheduleConnectQuote(player, settings.JoinQuotes.ConnectDelaySeconds, 0);
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null)
            {
                return;
            }

            ulong userId = player.userID;
            if (connectTimers.TryGetValue(userId, out Timer pending))
            {
                pending?.Destroy();
                connectTimers.Remove(userId);
            }

            lastMiniDismountAt.Remove(userId);
        }

        private void ScheduleConnectQuote(BasePlayer player, float delay, int attempt)
        {
            ulong userId = player.userID;
            if (connectTimers.TryGetValue(userId, out Timer existing))
            {
                existing?.Destroy();
                connectTimers.Remove(userId);
            }

            connectTimers[userId] = timer.Once(delay, () =>
            {
                connectTimers.Remove(userId);
                if (!settings.Enabled || !settings.JoinQuotes.Enabled || !settings.JoinQuotes.SendOnConnect)
                {
                    return;
                }

                if (player == null || !player.IsConnected || player.IsNpc)
                {
                    return;
                }

                if (player.HasPlayerFlag(BasePlayer.PlayerFlags.ReceivingSnapshot))
                {
                    if (attempt < 15)
                    {
                        ScheduleConnectQuote(player, 2f, attempt + 1);
                    }
                    return;
                }

                TryBroadcastFirstJoin(player);
                SendRandomQuote(player);
            });
        }

        [ChatCommand("quote")]
        private void QuoteCommand(BasePlayer player, string command, string[] args) => HandleQuoteCommand(player);

        [ChatCommand("motto")]
        private void MottoCommand(BasePlayer player, string command, string[] args) => HandleQuoteCommand(player);

        private void HandleQuoteCommand(BasePlayer player)
        {
            if (player == null || !player.IsConnected || player.IsNpc)
            {
                return;
            }

            if (!settings.Enabled || !settings.JoinQuotes.Enabled)
            {
                return;
            }

            if (CheckCooldown(lastQuoteCommandAt, player.userID, settings.JoinQuotes.QuoteCommandCooldownSeconds, out float remain))
            {
                ClientLang clientLang = GetClientLang(player);
                int sec = Mathf.CeilToInt(remain);
                SendReply(player, clientLang == ClientLang.Zh
                    ? $"<color={ColorTruth}>[真理部]</color> 思想学习请勿贪杯，{sec} 秒后再抽下一句。"
                    : (clientLang == ClientLang.Ru
                        ? $"<color={ColorTruth}>[Министерство правды]</color> Политзанятия хороши в меру. Следующая цитата — через {sec} с."
                        : $"<color={ColorTruth}>[Ministry of Truth]</color> Slow down on the ideology—try again in {sec}s."));
                return;
            }

            SendRandomQuote(player);
        }

        private void SendRandomQuote(BasePlayer player)
        {
            List<QuoteEntry> quotes = settings.JoinQuotes.Quotes;
            if (quotes == null || quotes.Count == 0)
            {
                return;
            }

            int index = PickNonRepeatingQuoteIndex(player.userID, quotes.Count);
            QuoteEntry entry = quotes[index];
            if (entry == null)
            {
                return;
            }

            ClientLang clientLang = GetClientLang(player);
            string formatted = FormatTaggedLine(entry, clientLang, null);
            if (!string.IsNullOrEmpty(formatted))
            {
                SendReply(player, formatted);
            }
        }

        private int PickNonRepeatingQuoteIndex(ulong userId, int count)
        {
            if (count <= 1)
            {
                return 0;
            }

            int maxHistory = Math.Min(settings.JoinQuotes.RecentHistorySize, count - 1);
            if (maxHistory <= 0)
            {
                return UnityEngine.Random.Range(0, count);
            }

            if (!recentQuotes.TryGetValue(userId, out Queue<int> history))
            {
                PruneIfLarge(recentQuotes, 500);
                history = new Queue<int>(maxHistory + 1);
                recentQuotes[userId] = history;
            }

            int chosen = UnityEngine.Random.Range(0, count);
            for (int attempt = 0; attempt < 8 && history.Contains(chosen); attempt++)
            {
                chosen = UnityEngine.Random.Range(0, count);
            }

            if (history.Contains(chosen))
            {
                for (int i = 0; i < count; i++)
                {
                    if (!history.Contains(i))
                    {
                        chosen = i;
                        break;
                    }
                }
            }

            history.Enqueue(chosen);
            while (history.Count > maxHistory)
            {
                history.Dequeue();
            }

            return chosen;
        }

        #endregion

        #region Four Ministries Death Broadcasts

        private void OnEntityDismounted(BaseMountable mountable, BasePlayer player)
        {
            if (!settings.Enabled || !settings.DeathBroadcast.Enabled)
            {
                return;
            }

            if (!IsRealPlayer(player) || mountable == null)
            {
                return;
            }

            BaseVehicle vehicle = mountable.VehicleParent();
            if (IsPlayerHelicopter(vehicle))
            {
                PruneIfLarge(lastMiniDismountAt, 500);
                lastMiniDismountAt[player.userID] = Time.realtimeSinceStartup;
            }
        }

        private void OnEntityDeath(BaseCombatEntity entity, HitInfo info)
        {
            if (!settings.Enabled || !settings.DeathBroadcast.Enabled)
            {
                return;
            }

            BasePlayer player = entity as BasePlayer;
            if (!IsRealPlayer(player))
            {
                return;
            }

            if (settings.DeathBroadcast.IgnoreSleepers && !player.IsConnected)
            {
                return;
            }

            if (CheckCooldown(lastDeathBroadcastAt, player.userID, settings.DeathBroadcast.PerPlayerCooldownSeconds, out _))
            {
                return;
            }

            QuoteEntry entry = TryGetMonumentBeastDeathEntry(info);
            if (entry == null)
            {
                string category = ClassifyDeathCause(player, info);
                entry = PickDeathEntry(category);
            }
            if (entry == null)
            {
                return;
            }

            string safeName = SanitizeDisplayName(player.displayName);
            string msgZh = FormatTaggedLine(entry, ClientLang.Zh, safeName);
            string msgEn = FormatTaggedLine(entry, ClientLang.En, safeName);
            string msgRu = FormatTaggedLine(entry, ClientLang.Ru, safeName);

            foreach (BasePlayer recipient in BasePlayer.activePlayerList)
            {
                if (recipient == null || !recipient.IsConnected || recipient.IsNpc)
                {
                    continue;
                }

                ClientLang recipientLang = GetClientLang(recipient);
                string line = recipientLang == ClientLang.Zh
                    ? msgZh
                    : (recipientLang == ClientLang.Ru ? msgRu : msgEn);
                if (!string.IsNullOrEmpty(line))
                {
                    SendReply(recipient, line);
                }
            }
        }

        private QuoteEntry TryGetMonumentBeastDeathEntry(HitInfo info)
        {
            if (info?.Initiator == null || MonumentBeasts == null || !MonumentBeasts.IsLoaded)
            {
                return null;
            }

            if (!(info.Initiator is Rust.Ai.Gen2.BaseNPC2))
            {
                return null;
            }

            var payload = MonumentBeasts.Call("GetCustomDeathBroadcast", info.Initiator) as Dictionary<string, string>;
            if (payload == null)
            {
                return null;
            }

            payload.TryGetValue("ministry", out string ministry);
            payload.TryGetValue("zh", out string zh);
            payload.TryGetValue("en", out string en);
            payload.TryGetValue("ru", out string ru);
            if (string.IsNullOrWhiteSpace(zh) && string.IsNullOrWhiteSpace(en) && string.IsNullOrWhiteSpace(ru))
            {
                return null;
            }

            switch ((ministry ?? string.Empty).ToLowerInvariant())
            {
                case "love":
                    return MakeQuote("友爱部", "Ministry of Love", "Министерство любви", ColorLove, zh, en, ru);
                case "plenty":
                    return MakeQuote("富裕部", "Ministry of Plenty", "Министерство изобилия", ColorPlenty, zh, en, ru);
                case "peace":
                    return MakeQuote("和平部", "Ministry of Peace", "Министерство мира", ColorPeace, zh, en, ru);
                default:
                    return MakeQuote("真理部", "Ministry of Truth", "Министерство правды", ColorTruth, zh, en, ru);
            }
        }

        private string ClassifyDeathCause(BasePlayer player, HitInfo info)
        {
            DamageType majority = info != null
                ? info.damageTypes.GetMajorityDamageType()
                : player.lastDamage;

            // 1. ZaoPills respawn pills (Sodium Nitrite / Broken Glass)
            if (majority == DamageType.Suicide || info == null || info.Initiator == player)
            {
                string zaoDrug = QueryZaoRespawnDrug(player, info);
                if (zaoDrug == "sodium_nitrite")
                {
                    return "zao_sodium";
                }
                if (zaoDrug == "broken_glass")
                {
                    return "zao_glass";
                }
            }

            if (majority == DamageType.Suicide)
            {
                return "suicide";
            }

            // 2. Minicopter / player helicopter crash
            if (WasMinicopterDeath(player, info, majority))
            {
                return "minicopter";
            }

            BaseEntity initiator = info?.Initiator;

            // 3. Heavy ordnance (Patrol Helicopter / Bradley APC)
            if (IsHeavyOrdnance(initiator, info))
            {
                return "heavy_ordnance";
            }

            // 4. Armed NPCs / turrets (Scientists, Heavy Scientists, Convoy/Train/Raid guards)
            if (IsScientistOrDefense(initiator, info))
            {
                return "scientist";
            }

            // 5. Wildlife
            if (IsAnimal(initiator) || majority == DamageType.Bite)
            {
                return "animal";
            }

            // 6. Environmental & self-inflicted causes
            switch (majority)
            {
                case DamageType.Drowned:
                    return "drowning";
                case DamageType.Fall:
                    return "fall";
                case DamageType.Radiation:
                case DamageType.RadiationExposure:
                    return "radiation";
                case DamageType.Cold:
                case DamageType.ColdExposure:
                    return "cold_heat";
                case DamageType.Explosion:
                    return "explosion_fire";
                case DamageType.Heat:
                    return "fire_burn";
                default:
                    return "fallback";
            }
        }

        private string QueryZaoRespawnDrug(BasePlayer player, HitInfo info)
        {
            if (ZaoPills == null || !ZaoPills.IsLoaded)
            {
                return null;
            }

            try
            {
                object drugObj = ZaoPills.Call("GetZaoRespawnDeathDrugId", player, info);
                if (drugObj is string drugId && !string.IsNullOrEmpty(drugId))
                {
                    return drugId;
                }

                // Fallback for older loaded ZaoPills that only exposes IsZaoDrugDeathExperienceExempt
                object exemptObj = ZaoPills.Call("IsZaoDrugDeathExperienceExempt", player, info);
                if (exemptObj is bool isSodium && isSodium)
                {
                    return "sodium_nitrite";
                }
            }
            catch
            {
                // Keep death broadcasts resilient if ZaoPills is mid-reload
            }

            return null;
        }

        private bool WasMinicopterDeath(BasePlayer player, HitInfo info, DamageType majority)
        {
            if (player.isMounted && IsPlayerHelicopter(player.GetMountedVehicle()))
            {
                return true;
            }

            if (info?.Initiator != null && IsPlayerHelicopter(info.Initiator))
            {
                return true;
            }

            if (lastMiniDismountAt.TryGetValue(player.userID, out float dismountedAt))
            {
                float elapsed = Time.realtimeSinceStartup - dismountedAt;
                if (elapsed >= 0f && elapsed <= settings.DeathBroadcast.MinicopterMemorySeconds &&
                    (majority == DamageType.Fall || majority == DamageType.Explosion ||
                     majority == DamageType.Blunt || majority == DamageType.Collision ||
                     majority == DamageType.Heat))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsPlayerHelicopter(BaseEntity entity)
        {
            if (entity == null)
            {
                return false;
            }

            if (entity is PlayerHelicopter)
            {
                return true;
            }

            string prefab = entity.ShortPrefabName;
            if (string.IsNullOrEmpty(prefab))
            {
                return false;
            }

            return prefab.IndexOf("minicopter", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   prefab.IndexOf("scraptransporthelicopter", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   prefab.IndexOf("attackhelicopter", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsHeavyOrdnance(BaseEntity initiator, HitInfo info)
        {
            if (initiator is PatrolHelicopter || initiator is BradleyAPC)
            {
                return true;
            }

            string initName = initiator?.ShortPrefabName;
            if (!string.IsNullOrEmpty(initName) &&
                (initName.IndexOf("patrolhelicopter", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 initName.IndexOf("bradley", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return true;
            }

            string weaponName = info?.WeaponPrefab?.ShortPrefabName;
            if (!string.IsNullOrEmpty(weaponName) &&
                (weaponName.IndexOf("rocket_heli", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 weaponName.IndexOf("bradley", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 weaponName.IndexOf("maincannon", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return true;
            }

            return false;
        }

        private static bool IsScientistOrDefense(BaseEntity initiator, HitInfo info)
        {
            BasePlayer attacker = info?.InitiatorPlayer;
            if (attacker != null && !IsRealPlayer(attacker))
            {
                return true;
            }

            if (initiator is AutoTurret || initiator is GunTrap || initiator is FlameTurret || initiator is SamSite)
            {
                return true;
            }

            return false;
        }

        private static bool IsAnimal(BaseEntity initiator)
        {
            if (initiator == null)
            {
                return false;
            }

            if (initiator is BaseAnimalNPC || initiator is SimpleShark)
            {
                return true;
            }

            if (initiator is BaseNpc && !(initiator is BasePlayer))
            {
                return true;
            }

            string prefab = initiator.ShortPrefabName;
            if (string.IsNullOrEmpty(prefab))
            {
                return false;
            }

            return prefab.IndexOf("bear", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   prefab.IndexOf("wolf", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   prefab.IndexOf("boar", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   prefab.IndexOf("tiger", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   prefab.IndexOf("panther", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   prefab.IndexOf("crocodile", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   prefab.IndexOf("shark", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   prefab.IndexOf("snake", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private QuoteEntry PickDeathEntry(string category)
        {
            Dictionary<string, List<QuoteEntry>> categories = settings.DeathBroadcast.Categories;
            if (categories == null || categories.Count == 0)
            {
                return null;
            }

            if (!categories.TryGetValue(category, out List<QuoteEntry> list) || list == null || list.Count == 0)
            {
                if (!categories.TryGetValue("fallback", out list) || list == null || list.Count == 0)
                {
                    return null;
                }
                category = "fallback";
            }

            if (list.Count == 1)
            {
                return list[0];
            }

            int lastIndex = lastDeathIndexByCategory.TryGetValue(category, out int prev) ? prev : -1;
            int chosen = UnityEngine.Random.Range(0, list.Count);
            if (chosen == lastIndex)
            {
                chosen = (chosen + 1) % list.Count;
            }

            lastDeathIndexByCategory[category] = chosen;
            return list[chosen];
        }

        #endregion

        #region Linux Geek Commands (/sudo, /neofetch, /uptime)

        [ChatCommand("sudo")]
        private void SudoCommand(BasePlayer player, string command, string[] args)
        {
            if (!CanRunGeekCommand(player))
            {
                return;
            }

            ClientLang clientLang = GetClientLang(player);
            string safeName = SanitizeDisplayName(player.displayName);
            if (safeName.Length == 0)
            {
                safeName = clientLang == ClientLang.Ru ? "без имени" : "Resident";
            }

            if (player.IsAdmin)
            {
                string adminTemplate = PickText(clientLang,
                    settings.GeekCommands.SudoAdminZh,
                    settings.GeekCommands.SudoAdminEn,
                    settings.GeekCommands.SudoAdminRu);
                string adminMsg = adminTemplate.Replace("{name}", safeName);
                string adminTag = clientLang == ClientLang.Zh
                    ? "真理部 · sudo"
                    : (clientLang == ClientLang.Ru && !string.IsNullOrWhiteSpace(settings.GeekCommands.SudoAdminRu)
                        ? "Министерство правды · sudo"
                        : "Ministry of Truth · sudo");
                SendReply(player, $"<color={ColorTruth}>[{adminTag}]</color> {adminMsg}");
                return;
            }

            string joinedArgs = args != null && args.Length > 0 ? string.Join(" ", args).Trim() : string.Empty;
            if (!string.IsNullOrEmpty(joinedArgs) && settings.GeekCommands.SudoEasterEggs != null)
            {
                for (int i = 0; i < settings.GeekCommands.SudoEasterEggs.Count; i++)
                {
                    SudoEasterEgg egg = settings.GeekCommands.SudoEasterEggs[i];
                    if (egg == null || string.IsNullOrWhiteSpace(egg.Match))
                    {
                        continue;
                    }

                    if (MatchesSudoPattern(joinedArgs, egg.Match))
                    {
                        string tag;
                        string rawBody;
                        if (clientLang == ClientLang.Zh)
                        {
                            bool hasZh = !string.IsNullOrWhiteSpace(egg.Zh);
                            rawBody = hasZh ? egg.Zh : egg.En;
                            tag = hasZh ? egg.TagZh : egg.TagEn;
                        }
                        else if (clientLang == ClientLang.Ru && !string.IsNullOrWhiteSpace(egg.Ru))
                        {
                            rawBody = egg.Ru;
                            tag = !string.IsNullOrWhiteSpace(egg.TagRu) ? egg.TagRu : egg.TagEn;
                        }
                        else
                        {
                            bool hasEn = !string.IsNullOrWhiteSpace(egg.En);
                            rawBody = hasEn ? egg.En : egg.Zh;
                            tag = hasEn ? egg.TagEn : egg.TagZh;
                        }

                        string body = (rawBody ?? string.Empty).Replace("{name}", safeName);
                        string color = string.IsNullOrWhiteSpace(egg.Color) ? ColorLove : egg.Color;
                        SendReply(player, $"<color={color}>[{tag}]</color> {body}");
                        return;
                    }
                }
            }

            string deniedTemplate = PickText(clientLang,
                settings.GeekCommands.SudoDeniedZh,
                settings.GeekCommands.SudoDeniedEn,
                settings.GeekCommands.SudoDeniedRu);
            string denied = deniedTemplate.Replace("{name}", safeName);
            string deniedTag = clientLang == ClientLang.Zh
                ? "友爱部 · sudo"
                : (clientLang == ClientLang.Ru && !string.IsNullOrWhiteSpace(settings.GeekCommands.SudoDeniedRu)
                    ? "Министерство любви · sudo"
                    : "Ministry of Love · sudo");
            SendReply(player, $"<color={ColorLove}>[{deniedTag}]</color> {denied}");
        }

        private static bool MatchesSudoPattern(string input, string pattern)
        {
            string trimmed = pattern.Trim();
            if (trimmed.IndexOf(' ') >= 0)
            {
                return input.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0;
            }

            // Single-token patterns match on word boundary (e.g. "su" matches "su" or "su -" but not "status")
            string[] tokens = input.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < tokens.Length; i++)
            {
                if (tokens[i].Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        [ChatCommand("uptime")]
        private void UptimeCommand(BasePlayer player, string command, string[] args)
        {
            if (!CanRunGeekCommand(player))
            {
                return;
            }

            RefreshHostStats();
            ClientLang clientLang = GetClientLang(player);
            string gameTime = FormatGameTime();
            string hostUp = FormatDuration(cachedHostUptimeSeconds, clientLang);
            string srvUp = FormatDuration(Time.realtimeSinceStartup, clientLang);
            int online = CountOnlinePlayers();
            int maxPlayers = ConVar.Server.maxplayers;
            int fps = Performance.report.frameRate;

            if (clientLang == ClientLang.Zh)
            {
                SendReply(player,
                    $"<color={ColorTruth}>[园区终端 · uptime]</color> {gameTime} up 宿主机 {hostUp} (服务端 {srvUp}), " +
                    $"{online}/{maxPlayers} 位访客, load: {cachedLoadAvg}, {fps} FPS");
            }
            else if (clientLang == ClientLang.Ru)
            {
                SendReply(player,
                    $"<color={ColorTruth}>[Терминал комплекса · uptime]</color> {gameTime} · аптайм хоста {hostUp} (сервера {srvUp}), " +
                    $"посетителей: {online}/{maxPlayers}, средняя нагрузка: {cachedLoadAvg}, {fps} FPS");
            }
            else
            {
                SendReply(player,
                    $"<color={ColorTruth}>[Facility Terminal · uptime]</color> {gameTime} up {hostUp} (server {srvUp}), " +
                    $"{online}/{maxPlayers} residents, load average: {cachedLoadAvg}, {fps} FPS");
            }
        }

        [ChatCommand("neofetch")]
        private void NeofetchCommand(BasePlayer player, string command, string[] args)
        {
            if (!CanRunGeekCommand(player))
            {
                return;
            }

            RefreshHostStats();
            ClientLang clientLang = GetClientLang(player);
            string gameTime = FormatGameTime();
            bool isNight = TOD_Sky.Instance != null && TOD_Sky.Instance.IsNight;
            int nightMult = 1;
            if (NightGather != null && NightGather.IsLoaded)
            {
                object multObj = NightGather.Call("GetNightMultiplier");
                nightMult = multObj is int m ? m : 5;
            }
            bool nightGatherActive = isNight && nightMult > 1;

            string hostUp = FormatDuration(cachedHostUptimeSeconds, clientLang);
            string srvUp = FormatDuration(Time.realtimeSinceStartup, clientLang);
            int online = CountOnlinePlayers();
            int maxPlayers = ConVar.Server.maxplayers;
            int fps = Performance.report.frameRate;

            var sb = new StringBuilder(512);
            if (clientLang == ClientLang.Zh)
            {
                string shiftLabel = nightGatherActive
                    ? $"<color={ColorPlenty}>夜班 {nightMult}x 采集中</color>"
                    : (isNight ? "夜间" : "白班 1x");

                sb.AppendLine($"<color={ColorPlenty}>   /\\_/\\</color>   <color={ColorTruth}>root@catserver-pve</color>");
                sb.AppendLine($"<color={ColorPlenty}>  ( o.o )</color>  园区: {settings.GeekCommands.FacilityNameZh}");
                sb.AppendLine($"<color={ColorPlenty}>   > ^ <</color>   系统: {settings.GeekCommands.OsLabel}");
                sb.AppendLine($"<color={ColorTruth}>内核:</color> {settings.GeekCommands.KernelLabel}");
                sb.AppendLine($"<color={ColorTruth}>机房:</color> {settings.GeekCommands.HostLabelZh}");
                sb.AppendLine($"<color={ColorTruth}>开机:</color> 宿主机 {hostUp} | 服务端 {srvUp}");
                sb.AppendLine($"<color={ColorTruth}>考勤:</color> {online}/{maxPlayers} 在线 | {fps} FPS | 负载 {cachedLoadAvg}");
                sb.Append($"<color={ColorTruth}>时刻:</color> {gameTime} ({shiftLabel}) | 地图 {ConVar.Server.worldsize}");
            }
            else if (clientLang == ClientLang.Ru)
            {
                string shiftLabel = nightGatherActive
                    ? $"<color={ColorPlenty}>Ночная смена ×{nightMult}</color>"
                    : (isNight ? "Ночь" : "Дневная смена ×1");
                string facilityName = PickText(clientLang,
                    settings.GeekCommands.FacilityNameZh,
                    settings.GeekCommands.FacilityNameEn,
                    settings.GeekCommands.FacilityNameRu);
                string hostLabel = PickText(clientLang,
                    settings.GeekCommands.HostLabelZh,
                    settings.GeekCommands.HostLabelEn,
                    settings.GeekCommands.HostLabelRu);

                sb.AppendLine($"<color={ColorPlenty}>   /\\_/\\</color>   <color={ColorTruth}>root@catserver-pve</color>");
                sb.AppendLine($"<color={ColorPlenty}>  ( o.o )</color>  Комплекс: {facilityName}");
                sb.AppendLine($"<color={ColorPlenty}>   > ^ <</color>   ОС: {settings.GeekCommands.OsLabel}");
                sb.AppendLine($"<color={ColorTruth}>Ядро:</color> {settings.GeekCommands.KernelLabel}");
                sb.AppendLine($"<color={ColorTruth}>Хост:</color> {hostLabel}");
                sb.AppendLine($"<color={ColorTruth}>Аптайм:</color> хост {hostUp} | сервер {srvUp}");
                sb.AppendLine($"<color={ColorTruth}>Явка:</color> {online}/{maxPlayers} онлайн | {fps} FPS | нагрузка {cachedLoadAvg}");
                sb.Append($"<color={ColorTruth}>Время:</color> {gameTime} ({shiftLabel}) | Карта {ConVar.Server.worldsize}");
            }
            else
            {
                string shiftLabel = nightGatherActive
                    ? $"<color={ColorPlenty}>Night {nightMult}x Gather</color>"
                    : (isNight ? "Night" : "Day 1x");

                sb.AppendLine($"<color={ColorPlenty}>   /\\_/\\</color>   <color={ColorTruth}>root@catserver-pve</color>");
                sb.AppendLine($"<color={ColorPlenty}>  ( o.o )</color>  Facility: {settings.GeekCommands.FacilityNameEn}");
                sb.AppendLine($"<color={ColorPlenty}>   > ^ <</color>   OS: {settings.GeekCommands.OsLabel}");
                sb.AppendLine($"<color={ColorTruth}>Kernel:</color> {settings.GeekCommands.KernelLabel}");
                sb.AppendLine($"<color={ColorTruth}>Host:</color> {settings.GeekCommands.HostLabelEn}");
                sb.AppendLine($"<color={ColorTruth}>Uptime:</color> host {hostUp} | server {srvUp}");
                sb.AppendLine($"<color={ColorTruth}>Status:</color> {online}/{maxPlayers} online | {fps} FPS | load {cachedLoadAvg}");
                sb.Append($"<color={ColorTruth}>Clock:</color> {gameTime} ({shiftLabel}) | Map {ConVar.Server.worldsize}");
            }

            SendReply(player, sb.ToString());
        }

        private bool CanRunGeekCommand(BasePlayer player)
        {
            if (player == null || !player.IsConnected || player.IsNpc)
            {
                return false;
            }

            if (!settings.Enabled || !settings.GeekCommands.Enabled)
            {
                return false;
            }

            if (CheckCooldown(lastGeekCommandAt, player.userID, settings.GeekCommands.CooldownSeconds, out float remain))
            {
                ClientLang clientLang = GetClientLang(player);
                int sec = Mathf.CeilToInt(remain);
                SendReply(player, clientLang == ClientLang.Zh
                    ? $"<color={ColorTruth}>[园区终端]</color> 终端散热中，请 {sec} 秒后再试。"
                    : (clientLang == ClientLang.Ru
                        ? $"<color={ColorTruth}>[Терминал комплекса]</color> Терминал остывает. Повторите через {sec} с."
                        : $"<color={ColorTruth}>[Facility Terminal]</color> Terminal cooling down; retry in {sec}s."));
                return false;
            }

            return true;
        }

        private void RefreshHostStats()
        {
            float now = Time.realtimeSinceStartup;
            if (now - hostStatsCachedAt < 5f && cachedHostUptimeSeconds >= 0d)
            {
                return;
            }

            hostStatsCachedAt = now;

            try
            {
                if (File.Exists("/proc/uptime"))
                {
                    string content = File.ReadAllText("/proc/uptime").Trim();
                    int space = content.IndexOf(' ');
                    string token = space > 0 ? content.Substring(0, space) : content;
                    if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) && seconds >= 0d)
                    {
                        cachedHostUptimeSeconds = seconds;
                    }
                }
            }
            catch
            {
                // Fall back to Environment.TickCount64 below
            }

            if (cachedHostUptimeSeconds < 0d)
            {
                cachedHostUptimeSeconds = Time.realtimeSinceStartupAsDouble;
            }

            try
            {
                if (File.Exists("/proc/loadavg"))
                {
                    string[] parts = File.ReadAllText("/proc/loadavg").Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 3)
                    {
                        cachedLoadAvg = $"{parts[0]}, {parts[1]}, {parts[2]}";
                    }
                }
            }
            catch
            {
                cachedLoadAvg = "n/a";
            }
        }

        #endregion

        #region Console Status

        [ConsoleCommand("catflavor.status")]
        private void StatusCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Connection != null && arg.Connection.authLevel < 2)
            {
                return;
            }

            RefreshHostStats();
            int quoteCount = settings.JoinQuotes.Quotes?.Count ?? 0;
            int deathCategories = settings.DeathBroadcast.Categories?.Count ?? 0;
            int deathTemplates = 0;
            if (settings.DeathBroadcast.Categories != null)
            {
                foreach (var pair in settings.DeathBroadcast.Categories)
                {
                    if (pair.Value != null)
                    {
                        deathTemplates += pair.Value.Count;
                    }
                }
            }

            arg.ReplyWith(
                $"enabled={settings.Enabled} quotes={settings.JoinQuotes.Enabled}({quoteCount}) " +
                $"deaths={settings.DeathBroadcast.Enabled}({deathCategories} cats/{deathTemplates} lines) " +
                $"geek={settings.GeekCommands.Enabled} hostUptime={FormatDuration(cachedHostUptimeSeconds, ClientLang.En)} load={cachedLoadAvg}");
        }

        #endregion

        #region Helpers

        private static bool IsRealPlayer(BasePlayer player)
        {
            return player != null && !player.IsNpc && player.userID.IsSteamId();
        }

        private enum ClientLang
        {
            En,
            Zh,
            Ru
        }

        private ClientLang GetClientLang(BasePlayer player)
        {
            if (player == null)
            {
                return ClientLang.En;
            }

            string language = lang.GetLanguage(player.UserIDString);
            if (string.IsNullOrEmpty(language))
            {
                return ClientLang.En;
            }

            if (language.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            {
                return ClientLang.Zh;
            }

            if (language.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
            {
                return ClientLang.Ru;
            }

            return ClientLang.En;
        }

        private static string PickText(ClientLang clientLang, string zh, string en, string ru)
        {
            if (clientLang == ClientLang.Zh)
            {
                return !string.IsNullOrWhiteSpace(zh) ? zh : (en ?? string.Empty);
            }

            if (clientLang == ClientLang.Ru)
            {
                if (!string.IsNullOrWhiteSpace(ru))
                {
                    return ru;
                }
                return !string.IsNullOrWhiteSpace(en) ? en : (zh ?? string.Empty);
            }

            return !string.IsNullOrWhiteSpace(en) ? en : (zh ?? string.Empty);
        }

        private static string FormatTaggedLine(QuoteEntry entry, ClientLang clientLang, string playerName)
        {
            if (entry == null)
            {
                return string.Empty;
            }

            string tag;
            string body;
            if (clientLang == ClientLang.Zh)
            {
                bool hasZh = !string.IsNullOrWhiteSpace(entry.Zh);
                body = hasZh ? entry.Zh : entry.En;
                tag = hasZh ? entry.TagZh : entry.TagEn;
            }
            else if (clientLang == ClientLang.Ru)
            {
                if (!string.IsNullOrWhiteSpace(entry.Ru))
                {
                    body = entry.Ru;
                    tag = !string.IsNullOrWhiteSpace(entry.TagRu) ? entry.TagRu : entry.TagEn;
                }
                else
                {
                    bool hasEn = !string.IsNullOrWhiteSpace(entry.En);
                    body = hasEn ? entry.En : entry.Zh;
                    tag = hasEn ? entry.TagEn : entry.TagZh;
                }
            }
            else
            {
                bool hasEn = !string.IsNullOrWhiteSpace(entry.En);
                body = hasEn ? entry.En : entry.Zh;
                tag = hasEn ? entry.TagEn : entry.TagZh;
            }

            if (string.IsNullOrWhiteSpace(body))
            {
                return string.Empty;
            }

            if (playerName != null)
            {
                if (playerName.Length == 0)
                {
                    playerName = clientLang == ClientLang.Ru ? "без имени" : "Resident";
                }
                body = body.Replace("{name}", playerName);
            }

            if (string.IsNullOrWhiteSpace(tag))
            {
                return body;
            }

            string color = string.IsNullOrWhiteSpace(entry.Color) ? ColorPlenty : entry.Color;
            return $"<color={color}>[{tag}]</color> {body}";
        }

        private static string SanitizeDisplayName(string raw)
        {
            return (raw ?? string.Empty).Replace("<", string.Empty).Replace(">", string.Empty).Trim();
        }

        private static bool CheckCooldown(Dictionary<ulong, float> table, ulong userId, float cooldownSeconds, out float remaining)
        {
            remaining = 0f;
            if (cooldownSeconds <= 0f)
            {
                return false;
            }

            float now = Time.realtimeSinceStartup;
            if (table.TryGetValue(userId, out float lastAt))
            {
                float elapsed = now - lastAt;
                if (elapsed >= 0f && elapsed < cooldownSeconds)
                {
                    remaining = cooldownSeconds - elapsed;
                    return true;
                }
            }

            PruneIfLarge(table, 500);
            table[userId] = now;
            return false;
        }

        private static void PruneIfLarge<TValue>(Dictionary<ulong, TValue> dict, int limit)
        {
            if (dict.Count > limit)
            {
                dict.Clear();
            }
        }

        private static int CountOnlinePlayers()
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

        private static string FormatGameTime()
        {
            TOD_Sky sky = TOD_Sky.Instance;
            if (sky == null || sky.Cycle == null)
            {
                return "--:--";
            }

            float hour = sky.Cycle.Hour;
            int h = Math.Max(0, Math.Min(23, (int)Math.Floor(hour)));
            int m = Math.Max(0, Math.Min(59, (int)Math.Floor((hour - h) * 60f)));
            return $"{h:00}:{m:00}";
        }

        private static string FormatDuration(double totalSeconds, ClientLang clientLang)
        {
            if (totalSeconds < 0d || double.IsNaN(totalSeconds) || double.IsInfinity(totalSeconds))
            {
                if (clientLang == ClientLang.Zh) return "未知";
                if (clientLang == ClientLang.Ru) return "неизвестно";
                return "unknown";
            }

            TimeSpan span = TimeSpan.FromSeconds(totalSeconds);
            int days = (int)span.TotalDays;
            if (clientLang == ClientLang.Zh)
            {
                if (days > 0)
                {
                    return $"{days}天 {span.Hours}小时 {span.Minutes}分";
                }
                if (span.Hours > 0)
                {
                    return $"{span.Hours}小时 {span.Minutes}分";
                }
                return $"{span.Minutes}分";
            }

            if (clientLang == ClientLang.Ru)
            {
                if (days > 0)
                {
                    return $"{days} дн. {span.Hours} ч {span.Minutes} мин";
                }
                if (span.Hours > 0)
                {
                    return $"{span.Hours} ч {span.Minutes} мин";
                }
                return $"{span.Minutes} мин";
            }

            if (days > 0)
            {
                return $"{days}d {span.Hours}h {span.Minutes}m";
            }
            if (span.Hours > 0)
            {
                return $"{span.Hours}h {span.Minutes}m";
            }
            return $"{span.Minutes}m";
        }

        #endregion
    }
}
