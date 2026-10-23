// Scaling bridge adapted from WhiteThunder's MIT EntityScaleManager 3.0.0.
// See MeteorShower.NOTICE.md and ../licenses/MIT-EntityScaleManager.txt.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Text;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("MeteorShower", "OWALabuy", "1.1.4")]
    [Description("PVE meteor showers with giant finite ore, diagonal flight and public reward crates.")]
    public sealed partial class MeteorShower : RustPlugin
    {
        private const string PatchId = "local.rustserver.meteorshower.v1";
        private const string C4Prefab = "assets/prefabs/tools/c4/explosive.timed.deployed.prefab";
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly FieldInfo HealthField = typeof(ResourceEntity).GetField("health", Members);
        private static readonly FieldInfo CreatorField = typeof(TimedExplosive).GetField("creatorPlayer", Members);
        private static readonly MethodInfo UpdateStageMethod = AccessTools.Method(typeof(StagedResourceEntity), "UpdateNetworkStage", Type.EmptyTypes);
        private static MeteorShower instance;
        [PluginReference] private Plugin BetterLoot, ZaoPills;
        private const string PowderItem = "zao:mineral_powder";
        private Harmony harmony;
        private Settings settings;
        private bool ready, unloading;
        private int serial;
        private readonly Dictionary<int, Node> nodes = new Dictionary<int, Node>();
        private readonly Dictionary<TimedExplosive, Charge> charges = new Dictionary<TimedExplosive, Charge>();
        private readonly Dictionary<LootContainer, float> crates = new Dictionary<LootContainer, float>();
        private readonly HashSet<LootContainer> filledCrates = new HashSet<LootContainer>();
        private readonly Dictionary<ulong, Actor> actors = new Dictionary<ulong, Actor>();
        private Audit audit = new Audit();
        private bool auditReady;

        // BEGIN METEOR PURE RULES -- used verbatim by offline behavior tests.
        public static class Rules
        {
            public const float FullMeshWidth = 4.676335f;
            // Circumscribed horizontal circle includes the native collision mesh, not only visual width.
            public static float Radius(float width) => width * .72f;
            public static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
            public static bool DryGround(float ground, float mapWater, float ocean)
                => Finite(ground) && Finite(mapWater) && Finite(ocean) && ground > Math.Max(mapWater, ocean) + .5f;
            public static bool WaterAllowed(float ground, float mapWater, float ocean, bool allowRivers, bool river, bool oceanArea)
                => Finite(ground) && Finite(mapWater) && Finite(ocean) &&
                    (allowRivers && river && !oceanArea || DryGround(ground, mapWater, ocean));
            public static bool ValidWidth(float width) => width == 10f || width == 20f || width == 30f;
            public static bool MayManage(bool admin, bool connected, bool enabled, bool ready) => admin && connected && enabled && ready;
            public static bool MaySpawn(bool admin, bool connected, bool alive, bool enabled, bool ready, int count, int limit)
                => MayManage(admin, connected, enabled, ready) && alive && count >= 0 && count < limit;
            public static bool MayMine(float width, string tool)
                => width != 30f && (tool == "pickaxe" || tool == "stone.pickaxe" || tool == "icepick.salvaged" || tool == "jackhammer");
            public static int RequiredC4(float width) => width == 10f ? 5 : width == 20f ? 10 : 15;
            public static float Scale(float width) => width / FullMeshWidth;
            public static bool ValidFraction(float f) => Finite(f) && f >= .01f && f <= 1f;
            public static float EdgeGap(float x, float z, float minX, float maxX, float minZ, float maxZ, float radius)
            {
                float dx = Math.Max(minX - x, Math.Max(0f, x - maxX));
                float dz = Math.Max(minZ - z, Math.Max(0f, z - maxZ));
                return (float)Math.Sqrt((double)dx * dx + (double)dz * dz) - radius;
            }
            public static int Budget(string mineral, float width)
            {
                int tier = width == 10f ? 1 : width == 20f ? 2 : 3;
                switch (mineral)
                {
                    case "stone": case "sulfur": return 200000 * tier;
                    case "metal": return tier == 3 ? 400000 : 135000 * tier;
                    case "hqm": return 2500 * tier;
                    default: return 0;
                }
            }
            public static string ItemName(string mineral)
                => mineral == "stone" ? "stones" : mineral == "metal" ? "metal.ore" : mineral == "sulfur" ? "sulfur.ore" : mineral == "hqm" ? "hq.metal.ore" : null;
            public static int PowderShare(int budget, int total, int before, int delivered)
                => budget <= 0 || total <= 0 || before < 0 || delivered < 0 || (long)before + delivered > total ? 0
                    : (int)(((long)before + delivered) * budget / total - (long)before * budget / total);
            public static int BlastShare(int total, int required)
                => total > 0 && required > 0 ? total / required : 0;
            public static int MiningShare(int total, float delay, float targetSeconds, float efficiency)
                => total <= 0 || !Finite(delay) || delay <= 0 || !Finite(targetSeconds) || targetSeconds <= 0 || !Finite(efficiency) || efficiency <= 0
                    ? 0 : (int)Math.Min(total, Math.Ceiling((double)total * delay * efficiency / targetSeconds));
            public static float Efficiency(string tool, float jackhammer)
                => tool == "jackhammer" ? jackhammer : tool == "stone.pickaxe" ? .75f : tool == "icepick.salvaged" ? 1.25f : 1f;
            public static bool AcceptBlast(ref bool consumed, bool attached, bool ownerBound, ref int blasts, int required)
            {
                if (consumed) return false;
                consumed = true; // even rejected/repeated callbacks cannot become a later successful charge.
                if (!attached || !ownerBound || blasts >= required) return false;
                blasts++; return true;
            }
        }
        // END METEOR PURE RULES

        private sealed partial class Settings
        {
            [JsonProperty("Enabled")] public bool Enabled = false;
            [JsonProperty("MaxActiveNodes")] public int MaxActiveNodes = 32;
            [JsonProperty("TestLifetimeMinutes")] public float LifetimeMinutes = 15f;
            [JsonProperty("EnableDepletion")] public bool Depletion = true;
            [JsonProperty("EnableRewards")] public bool Rewards = true;
            [JsonProperty("SmallPickSeconds")] public float SmallPickSeconds = 90f;
            [JsonProperty("MediumPickSeconds")] public float MediumPickSeconds = 240f;
            [JsonProperty("JackhammerEfficiency")] public float JackhammerEfficiency = 2f;
        }
        private sealed class Node
        {
            public int Id, PickHits, JackhammerHits, BlockedHits, AttachedC4, Blasts;
            public float Width, ExpireAt;
            public string Mineral, LastTool = "none";
            public Vector3 LastHit;
            public OreResourceEntity Ore;
            public VendingMachineMapMarker NameMarker;
            public MapMarkerGenericRadius RadiusMarker;
            public float NextMarkerAttempt, NextMarkerWarning;
            public Stock Stock;
            public bool ContainsCrate, Completing, Settling, Faulted, Falling, Preview;
            public PointPlan Plan;
            public int C4Count, PowderTotal;
            public string Wave;
            public readonly Dictionary<ulong, float> LastMineAt = new Dictionary<ulong, float>();
            public readonly Dictionary<ulong, float> LastToolHintAt = new Dictionary<ulong, float>();
        }
        private sealed class Charge
        {
            public Node Node;
            public bool Consumed, OwnerBound;
            public ulong Owner;
            public int ReservedAmount;
            public Vector3 LastPosition;
            public string Ticket;
        }
        // One stock shared by all miners and charges. Claimed units are removed BEFORE delivery hooks.
        public sealed class Stock
        {
            public int Total, Remaining, Reserved;
            public Stock(int total) { Total = Remaining = total; }
            public int Available => Math.Max(0, Remaining - Reserved);
            public int Reserve(int share)
            {
                int amount = Math.Min(Available, Math.Max(0, share));
                Reserved += amount; return amount;
            }
            public int Claim(int requested, bool reservation)
            {
                int amount = Math.Min(reservation ? Reserved : Available, Math.Max(0, requested));
                if (reservation) Reserved -= amount;
                Remaining -= amount; return amount;
            }
            public void Release(int amount) { Reserved -= Math.Min(Reserved, Math.Max(0, amount)); }
            public void Restore(int amount) { Remaining += Math.Min(Total - Remaining, Math.Max(0, amount)); }
        }
        private sealed class Actor
        {
            public ulong Id;
            public BasePlayer Player;
            public PlayerCorpse Corpse;
            public Vector3 LastPosition, DeathPosition;
            public bool Dead;
            public float NextResolveAt;
        }
        private sealed class Receipt
        {
            public string Id, Item, State, Ticket;
            public ulong Actor;
            public int Requested, Delivered;
            // Raw payment and medicine payment share one durable receipt, but never replay raw resources.
            public int PowderBudget, OreTotal, OreBefore, PowderRequested, PowderDelivered;
            public string PowderState;
            public Vector3 PowderPosition;
        }
        private sealed class Audit { public string Epoch; public long Sequence; public int Seed, Size; public double Created; public List<Receipt> Receipts = new List<Receipt>(); public List<ChargeTicket> Tickets = new List<ChargeTicket>(); }
        private struct Delivery { public int Delivered; public bool Uncertain; }
        protected override void LoadDefaultMessages()
        {
            var english = new Dictionary<string, string>
            {
                ["IncomingNow"] = "A meteor shower is arriving! Watch the sky.",
                ["IncomingWarning"] = "A meteor shower arrives in {0} minutes. Prepare your tools and explosives!",
                ["Postponed"] = "The meteor shower has been postponed: not enough safe landing sites were found.",
                ["C4Reserved"] = "Meteor ore: this C4 reserved {0} {1}; {2} remains available to mine.",
                ["C4ReservedDry"] = "Meteor dry run (no items): this C4 reserved {0} {1}; {2} remains available.",
                ["ToolTooWeak"] = "Your tool doesn't seem to make a dent… How could you break it apart?",
                ["PowderUnavailable"] = "Medicine material provider is unavailable; this ore cannot be harvested yet.",
                ["PowderReceived"] = "Received {0} mineral powder for medicine.",
                ["Gathered"] = "Meteor ore: received {0} {1}; {2} remains, {3} reserved.",
                ["GatheredDry"] = "Meteor dry run: simulated {0} {1}; {2} remains, {3} reserved.",
                ["RefundDry"] = "Meteor dry run: this C4 was cancelled; simulated refund of 1 C4 (no item created).",
                ["Mineral.stone"] = "stone",
                ["Mineral.metal"] = "metal ore",
                ["Mineral.sulfur"] = "sulfur ore",
                ["Mineral.hqm"] = "high quality metal ore",
                ["Rejected"] = "Rejected: {0}",
                ["Spawned"] = "Created controlled node #{0}; depletion={1}; rewards={2}; weak points disabled. {3}",
                ["SpawnFailed"] = "No controlled node retained: {0}",
                ["NearbyCreated"] = "Node #{0}; direction={1}; horizontal distance={2}m; center={3}; {4}",
                ["NearbyFailed"] = "No safe point within {0}m. Nothing spawned. Rejections: {1}",
                ["AutoSet"] = "Automatic={0}; existing next schedule retained.",
                ["CommandFailed"] = "Command failed: {0}",
                ["AdminOnly"] = "Administrator only.",
                ["TestAdminRequired"] = "Requires enabled/ready test bench and a connected in-game administrator.",
                ["TestUnavailable"] = "Must be alive; active test-node cap reached or prototype unavailable.",
                ["SpawnUsage"] = "Usage: meteor.node.spawn stone|metal|sulfur|hqm 10|20|30 <world X> <world Z>",
                ["ServerTestRequired"] = "Requires server console and enabled/ready test bench.",
                ["OneTesterRequired"] = "Requires exactly one living connected tester and a free node slot.",
                ["OnePlayerRequired"] = "Requires exactly one living connected player and a free test-node slot.",
                ["PointUsage"] = "Usage: meteor.node.testpoint stone|metal|sulfur|hqm 10|20|30 <X> <Z> [allow-natural]",
                ["NearUsage"] = "Usage: meteor.node.testnear stone|metal|sulfur|hqm 10|20|30 [search radius 160..1000m] [allow-natural]",
                ["UnknownNode"] = "Unknown live test ID. Use meteor.node.list.",
                ["NoNodes"] = "No test nodes.",
                ["StageUsage"] = "Usage: meteor.node.stage <test ID> <health fraction .01..1>; native stage thresholds apply.",
                ["NoRayHit"] = "No server collider hit within 200 m.",
                ["ClearUsage"] = "Usage: meteor.node.clear <test ID>|all",
                ["AllCleared"] = "Owned nodes, attached C4 and reward crates cleared; delivered items untouched.",
                ["NodeCleared"] = "Test node and attached C4 cleared; depletion mode cancels pending reservations.",
                ["StartUsage"] = "Usage: meteor.start [now]; now bypasses warning for admin acceptance only.",
                ["WaveQueued"] = "Paid wave queued; safe-site planning started.",
                ["AutoOffRequired"] = "Turn automatic events off before a visual preview.",
                ["PreviewQueued"] = "Unpaid visual preview queued; no mining rewards. Attached C4 is cancelled/refunded in reward mode.",
                ["EventsStopped"] = "Automatic events stopped; ore/flight cancelled, pending C4 refunds processed. Earned crates keep their deadlines.",
                ["AutoUsage"] = "Usage: meteor.auto on|off",
                ["SettlementUnavailable"] = "Paid settlement/storage unavailable.",
                ["CrateRetryRejected"] = "Unknown debt or existing owned crate; nothing replayed.",
                ["CrateRetryQueued"] = "Operator confirmed reward was never issued; earned crate queued once.",
                ["UnknownReceipt"] = "Unknown unresolved receipt.",
                ["ReviewRecorded"] = "Review recorded without replay; reload to restore normal readiness.",
                ["Reason.TerrainMetadata"] = "Terrain metadata unavailable.",
                ["Reason.MapBounds"] = "Footprint outside map bounds.",
                ["Reason.TerrainHeight"] = "Terrain height unavailable.",
                ["Reason.Water"] = "Footprint intersects disallowed water (ocean/lake).",
                ["Reason.TerrainUneven"] = "Test footprint crosses uneven terrain.",
                ["Reason.NoBuild"] = "Footprint intersects a native no-build volume.",
                ["Reason.Vehicle"] = "Vehicle inside landing footprint.",
                ["Reason.Building"] = "Less than 100 m from building/owned entity boundary.",
                ["Reason.Resource"] = "Test footprint overlaps an existing resource entity.",
                ["Reason.Player"] = "Player/sleeper inside test footprint; move everyone outside first.",
                ["Reason.Node"] = "Overlapping test node.",
                ["Reason.Road"] = "Road/rail corridor.",
                ["Reason.Zone"] = "Existing activity zone.",
                ["Reason.Planned"] = "Overlapping planned meteor.",
                ["Reason.Busy"] = "A wave is already preparing/falling.",
                ["Reason.Storage"] = "Paid settlement/storage is not ready.",
                ["Reason.PreviewOre"] = "Clear/finish existing ore before a visual preview.",
                ["Reason.Persist"] = "Wave schedule could not be persisted.",
                ["Direction.north"] = "north",
                ["Direction.northeast"] = "northeast",
                ["Direction.east"] = "east",
                ["Direction.southeast"] = "southeast",
                ["Direction.south"] = "south",
                ["Direction.southwest"] = "southwest",
                ["Direction.west"] = "west",
                ["Direction.northwest"] = "northwest",
                ["MapSmall"] = "Small meteor | {0} | {1}m",
                ["MapMedium"] = "Medium meteor | {0} | {1}m",
                ["MapLarge"] = "Large meteor | {0} | {1}m",
                ["MarkersUsage"] = "Usage: meteor.markers on|off (does not clear ores).",
                ["MarkersSet"] = "Meteor map markers enabled={0}; ore stock unchanged.",
            };
            var chinese = new Dictionary<string, string>
            {
                ["IncomingNow"] = "流星雨即将抵达！抬头留意天空。",
                ["IncomingWarning"] = "流星雨将在 {0} 分钟后抵达，准备好工具与炸药！",
                ["Postponed"] = "流星雨暂时推迟，尚未找到足够安全的落点。",
                ["C4Reserved"] = "流星矿：本枚 C4 预留 {0} {1}，剩余可采 {2}。",
                ["C4ReservedDry"] = "流星矿试运行（不发资源）：本枚 C4 预留 {0} {1}，剩余可采 {2}。",
                ["ToolTooWeak"] = "你的工具似乎刨不动它……怎样才能把它弄碎呢？",
                ["PowderUnavailable"] = "制药材料插件暂未就绪，这块流星矿暂不能采集。",
                ["PowderReceived"] = "获得制药用矿物粉末 {0} 份。",
                ["Gathered"] = "流星矿：获得 {0} {1}；剩余 {2}，已预留 {3}。",
                ["GatheredDry"] = "流星矿试运行：模拟获得 {0} {1}；剩余 {2}，已预留 {3}。",
                ["RefundDry"] = "流星矿试运行：该枚 C4 已取消，模拟返还 1 枚（测试模式不生成物品）。",
                ["Mineral.stone"] = "石头",
                ["Mineral.metal"] = "金属矿",
                ["Mineral.sulfur"] = "硫磺矿",
                ["Mineral.hqm"] = "高品质金属矿",
                ["Rejected"] = "已拒绝：{0}",
                ["Spawned"] = "已生成受控矿 #{0}；有限库存={1}；正式奖励={2}；弱点已关闭。{3}",
                ["SpawnFailed"] = "未保留受控矿：{0}",
                ["NearbyCreated"] = "矿 #{0}；方向={1}；水平距离={2} 米；中心={3}；{4}",
                ["NearbyFailed"] = "{0} 米内未找到安全落点，未生成矿。淘汰原因：{1}",
                ["AutoSet"] = "自动刷新={0}；保留已有的下一波计划时间。",
                ["CommandFailed"] = "命令未完成：{0}",
                ["AdminOnly"] = "仅管理员可用。",
                ["TestAdminRequired"] = "需要启用且就绪的诊断功能，以及已连接的游戏内管理员。",
                ["TestUnavailable"] = "需要存活；矿体数量可能已达上限或功能未就绪。",
                ["SpawnUsage"] = "用法：meteor.node.spawn stone|metal|sulfur|hqm 10|20|30 <世界 X> <世界 Z>",
                ["ServerTestRequired"] = "需要从服务端控制台执行，且诊断功能已启用并就绪。",
                ["OneTesterRequired"] = "需要恰好一名已连接且存活的测试玩家，以及空闲矿体名额。",
                ["OnePlayerRequired"] = "需要恰好一名已连接且存活的玩家，以及空闲矿体名额。",
                ["PointUsage"] = "用法：meteor.node.testpoint stone|metal|sulfur|hqm 10|20|30 <X> <Z> [allow-natural]",
                ["NearUsage"] = "用法：meteor.node.testnear stone|metal|sulfur|hqm 10|20|30 [搜索半径 160..1000 米] [allow-natural]",
                ["UnknownNode"] = "未找到该存活矿编号，请使用 meteor.node.list。",
                ["NoNodes"] = "没有受控矿体。",
                ["StageUsage"] = "用法：meteor.node.stage <矿编号> <血量比例 .01..1>；使用原生磨损阶段阈值。",
                ["NoRayHit"] = "200 米内未命中服务端碰撞体。",
                ["ClearUsage"] = "用法：meteor.node.clear <矿编号>|all",
                ["AllCleared"] = "本插件矿体、贴附 C4 和奖励箱已清理；已发物品保留。",
                ["NodeCleared"] = "矿体与贴附 C4 已清理；有限库存模式取消待爆预留。",
                ["StartUsage"] = "用法：meteor.start [now]；now 仅供管理员验收时跳过预告等待。",
                ["WaveQueued"] = "正式流星雨已排入，开始安全选点。",
                ["AutoOffRequired"] = "请先关闭自动活动，再启动视觉预览。",
                ["PreviewQueued"] = "无奖励视觉预览已排入，不发采矿资源；正式奖励模式下贴附 C4 会取消并返还。",
                ["EventsStopped"] = "自动活动已停止，矿体/飞行已取消，待退 C4 已处理；已赚箱子保留原期限。",
                ["AutoUsage"] = "用法：meteor.auto on|off",
                ["SettlementUnavailable"] = "正式物品结算或持久化尚未就绪。",
                ["CrateRetryRejected"] = "未找到待发记录或箱子已经存在；未重复发放。",
                ["CrateRetryQueued"] = "管理员已确认该奖励从未发出；箱子已排入一次发放。",
                ["UnknownReceipt"] = "未找到该未决结算记录。",
                ["ReviewRecorded"] = "核对已记录，未重复发物品；重载后恢复正常就绪状态。",
                ["Reason.TerrainMetadata"] = "地形数据不可用。",
                ["Reason.MapBounds"] = "矿体占地超出地图边界。",
                ["Reason.TerrainHeight"] = "地形高度不可用。",
                ["Reason.Water"] = "矿体占地侵入海洋或湖泊。",
                ["Reason.TerrainUneven"] = "矿体占地的地形高差过大。",
                ["Reason.NoBuild"] = "矿体侵入原生禁止建造范围。",
                ["Reason.Vehicle"] = "落地占地范围内有载具。",
                ["Reason.Building"] = "距建筑或玩家归属物外缘不足 100 米。",
                ["Reason.Resource"] = "矿体与现有天然资源重叠。",
                ["Reason.Player"] = "占地范围内有玩家或睡眠玩家，请先离开。",
                ["Reason.Node"] = "与现有流星矿重叠。",
                ["Reason.Road"] = "矿体侵入道路或铁路保护范围。",
                ["Reason.Zone"] = "与已有活动区域重叠。",
                ["Reason.Planned"] = "与本波其他计划矿体重叠。",
                ["Reason.Busy"] = "已有一波正在准备或坠落。",
                ["Reason.Storage"] = "正式结算或持久化尚未就绪。",
                ["Reason.PreviewOre"] = "启动视觉预览前请先清理或采完现有矿体。",
                ["Reason.Persist"] = "流星雨计划未能持久化保存。",
                ["Direction.north"] = "北",
                ["Direction.northeast"] = "东北",
                ["Direction.east"] = "东",
                ["Direction.southeast"] = "东南",
                ["Direction.south"] = "南",
                ["Direction.southwest"] = "西南",
                ["Direction.west"] = "西",
                ["Direction.northwest"] = "西北",
                ["MapSmall"] = "小型流星矿 | {0} | {1}米",
                ["MapMedium"] = "中型流星矿 | {0} | {1}米",
                ["MapLarge"] = "大型流星矿 | {0} | {1}米",
                ["MarkersUsage"] = "用法：meteor.markers on|off（不清理矿体）。",
                ["MarkersSet"] = "流星矿地图标记启用={0}；矿量保持不变。",
            };
            lang.RegisterMessages(english, this, "en");
            lang.RegisterMessages(chinese, this, "zh");
            lang.RegisterMessages(chinese, this, "zh-CN");
        }
        private string Text(BasePlayer player, string key, params object[] args)
            => string.Format(CultureInfo.InvariantCulture, lang.GetMessage(key, this, player?.UserIDString), args);
        private string Reason(BasePlayer player, string reason)
        {
            switch (reason)
            {
                case "Terrain metadata unavailable.": return Text(player, "Reason.TerrainMetadata");
                case "Footprint outside map bounds.": return Text(player, "Reason.MapBounds");
                case "Terrain height unavailable.": return Text(player, "Reason.TerrainHeight");
                case "Footprint intersects disallowed water (ocean/lake).": return Text(player, "Reason.Water");
                case "Test footprint crosses uneven terrain.": return Text(player, "Reason.TerrainUneven");
                case "Footprint intersects a native no-build volume.": return Text(player, "Reason.NoBuild");
                case "Vehicle inside landing footprint.": return Text(player, "Reason.Vehicle");
                case "Less than 100 m from building/owned entity boundary.": return Text(player, "Reason.Building");
                case "Test footprint overlaps an existing resource entity.": return Text(player, "Reason.Resource");
                case "Player/sleeper inside test footprint; move everyone outside first.": return Text(player, "Reason.Player");
                case "Overlapping test node.": return Text(player, "Reason.Node");
                case "Road/rail corridor.": return Text(player, "Reason.Road");
                case "Existing activity zone.": return Text(player, "Reason.Zone");
                case "Overlapping planned meteor.": return Text(player, "Reason.Planned");
                case "A wave is already preparing/falling.": return Text(player, "Reason.Busy");
                case "Paid settlement/storage is not ready.": return Text(player, "Reason.Storage");
                case "Clear/finish existing ore before a visual preview.": return Text(player, "Reason.PreviewOre");
                case "Wave schedule could not be persisted.": return Text(player, "Reason.Persist");
                default: return reason; // Preserve native exception detail and stable machine diagnostics.
            }
        }
        private void Say(BasePlayer player, string key, params object[] args)
        { if (player != null && player.IsConnected) SendReply(player, Text(player, key, args)); }
        private void Reply(ConsoleSystem.Arg arg, string key, params object[] args)
            => arg.ReplyWith(Text(arg.Player(), key, args));
        private void Broadcast(string key, params object[] args)
        {
            foreach (var player in BasePlayer.activePlayerList)
                if (player != null && player.IsConnected && !player.IsNpc) Say(player, key, args);
        }

        protected override void LoadDefaultConfig() { settings = new Settings(); SaveConfig(); }
        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<Settings>();
                if (settings == null || settings.MaxActiveNodes < 1 || settings.MaxActiveNodes > 32 ||
                    !Rules.Finite(settings.LifetimeMinutes) || settings.LifetimeMinutes < 1f || settings.LifetimeMinutes > 240f ||
                    settings.Rewards && !settings.Depletion || !Rules.Finite(settings.SmallPickSeconds) || settings.SmallPickSeconds < 60f || settings.SmallPickSeconds > 120f ||
                    !Rules.Finite(settings.MediumPickSeconds) || settings.MediumPickSeconds < 180f || settings.MediumPickSeconds > 300f ||
                    !Rules.Finite(settings.JackhammerEfficiency) || settings.JackhammerEfficiency <= 1f || settings.JackhammerEfficiency > 5f)
                    throw new Exception("Invalid node limit, lifetime, depletion/rewards gate, mining duration or jackhammer efficiency.");
            }
            catch (Exception ex)
            {
                settings = new Settings();
                PrintError("Invalid meteor configuration; disabled without overwriting it: " + ex.Message);
            }
        }
        protected override void SaveConfig() => Config.WriteObject(settings, true);
        private void OnServerInitialized()
        {
            if (!settings.Enabled) { Puts("MeteorShower disabled. No entities or patches created."); return; }
            instance = this;
            try
            {
                if (HealthField == null || UpdateStageMethod == null || CreatorField == null)
                    throw new MissingMemberException("Native diagnostic members unavailable.");
                LoadAudit();
                ValidateEventConfig(); LoadEventState();
                if (settings.Rewards && !auditReady) throw new Exception("Reward audit unavailable or contains uncertain delivery; live settlement closed.");
                harmony = new Harmony(PatchId);
                harmony.UnpatchAll(PatchId); // idempotent installation; never remove another plugin's patches.
                Patch(typeof(OreResourceEntity), "OnAttacked", new[] { typeof(HitInfo) }, nameof(OreAttackPrefix));
                Patch(typeof(TimedExplosive), "DoStick", new[] { typeof(Vector3), typeof(Vector3), typeof(BaseEntity), typeof(Collider) }, nameof(StickPrefix));
                Patch(typeof(TimedExplosive), "Explode", new[] { typeof(Vector3) }, nameof(ExplodePrefix));
                Patch(typeof(HackableLockedCrate), "CreateMapMarker", new[] { typeof(float) }, nameof(MarkerPrefix));
                Patch(typeof(LootContainer), "SpawnLoot", Type.EmptyTypes, nameof(LootRefreshPrefix));
                ready = true;
                timer.Every(5f, Sweep);
                timer.Every(1f, TickEvent);
                Puts("Meteor shower ready. Rewards=" + settings.Rewards + "; automatic=" + settings.Automatic + "; state=" + eventState.Phase);
            }
            catch (Exception ex)
            {
                ready = false; harmony?.UnpatchAll(PatchId); instance = null;
                PrintError("Meteor shower closed during initialization: " + ex.Message);
            }
        }
        private void Patch(Type type, string method, Type[] parameters, string prefix)
        {
            var original = AccessTools.Method(type, method, parameters);
            if (original == null) throw new MissingMethodException(type.Name, method);
            harmony.Patch(original, new HarmonyMethod(typeof(MeteorShower), prefix));
        }
        private void Unload()
        {
            unloading = true; ready = false; planningGrid = null; planningQuota = 0;
            // Cancel/refund known pending C4 before removing the patches; never invoke native explosions.
            foreach (var node in nodes.Values.ToArray()) RemoveNode(node);
            if (eventLoaded) SaveEventState(); // Keep already-earned crates alive until their original deadline on a normal reload.
            CheckpointMeteorAudit(true);
            actors.Clear();
            harmony?.UnpatchAll(PatchId);
            if (ReferenceEquals(instance, this)) instance = null;
        }
        // BEGIN METEOR NODE INDEX
        private readonly Dictionary<OreResourceEntity, Node> oreNodes = new Dictionary<OreResourceEntity, Node>();
        private void IndexNode(Node node)
        {
            nodes.Add(node.Id, node); oreNodes.Add(node.Ore, node);
        }
        private Node Find(BaseEntity entity) => entity is OreResourceEntity ore && oreNodes.TryGetValue(ore, out var node) &&
            ReferenceEquals(node.Ore, ore) && nodes.TryGetValue(node.Id, out var current) && ReferenceEquals(node, current) ? node : null;
        // END METEOR NODE INDEX
        // BEGIN METEOR CHARGE INDEX
        private sealed class ChargeSlot
        {
            public TimedExplosive Entity; public Charge Charge; public bool ActiveOwner;
            public LinkedListNode<ChargeSlot> All, Node;
        }
        private readonly LinkedList<ChargeSlot> chargeOrder = new LinkedList<ChargeSlot>();
        private readonly Dictionary<TimedExplosive, ChargeSlot> chargeSlots = new Dictionary<TimedExplosive, ChargeSlot>();
        private readonly Dictionary<Node, LinkedList<ChargeSlot>> nodeCharges = new Dictionary<Node, LinkedList<ChargeSlot>>();
        private readonly Dictionary<ulong, int> chargeOwners = new Dictionary<ulong, int>();
        private void IndexCharge(TimedExplosive entity, Charge charge)
        {
            charges.Add(entity, charge);
            var slot = new ChargeSlot { Entity = entity, Charge = charge, ActiveOwner = charge.OwnerBound && !charge.Consumed };
            slot.All = chargeOrder.AddLast(slot);
            if (!nodeCharges.TryGetValue(charge.Node, out var list)) nodeCharges.Add(charge.Node, list = new LinkedList<ChargeSlot>());
            slot.Node = list.AddLast(slot); chargeSlots.Add(entity, slot);
            if (slot.ActiveOwner) { chargeOwners.TryGetValue(charge.Owner, out int count); chargeOwners[charge.Owner] = count + 1; }
        }
        private void ConsumeChargeOwner(TimedExplosive entity)
        {
            if (!chargeSlots.TryGetValue(entity, out var slot) || !slot.ActiveOwner) return;
            slot.ActiveOwner = false;
            int count = chargeOwners[slot.Charge.Owner];
            if (count == 1) chargeOwners.Remove(slot.Charge.Owner); else chargeOwners[slot.Charge.Owner] = count - 1;
        }
        private void ForgetChargeIndex(TimedExplosive entity)
        {
            if (!chargeSlots.TryGetValue(entity, out var slot)) return;
            ConsumeChargeOwner(entity); chargeSlots.Remove(entity); chargeOrder.Remove(slot.All);
            var list = slot.Node.List; list.Remove(slot.Node);
            if (list.Count == 0) nodeCharges.Remove(slot.Charge.Node);
        }
        private KeyValuePair<TimedExplosive, Charge>[] NodeChargeSnapshot(Node node)
        {
            if (!nodeCharges.TryGetValue(node, out var list)) return Array.Empty<KeyValuePair<TimedExplosive, Charge>>();
            var result = new KeyValuePair<TimedExplosive, Charge>[list.Count]; int index = 0;
            foreach (var slot in list) result[index++] = new KeyValuePair<TimedExplosive, Charge>(slot.Entity, slot.Charge);
            return result;
        }
        // END METEOR CHARGE INDEX
        private void Sweep()
        {
            if (unloading) return;
            ProcessRefunds();
            ProcessPendingPowder();
            foreach (var actor in actors.Values) ObserveActor(actor);
            UpdateTicketPositions();
            foreach (var pair in charges.Where(p => p.Key == null || p.Key.IsDestroyed).ToArray()) RetireCharge(pair.Key, pair.Value, true);
            foreach (var crate in crates.ToArray())
                if (crate.Key == null || crate.Key.IsDestroyed || Time.realtimeSinceStartup >= crate.Value || crate.Key.inventory != null && crate.Key.inventory.itemList.Count == 0) RemoveCrate(crate.Key);
            foreach (var id in actors.Keys.Where(id => !chargeOwners.ContainsKey(id)).ToArray()) actors.Remove(id);
            foreach (var node in nodes.Values.ToArray())
                if (node.Ore == null || node.Ore.IsDestroyed || Time.realtimeSinceStartup >= node.ExpireAt) RemoveNode(node);
                else RefreshMapMarkers(node);
        }
        private void OnEntityKill(BaseNetworkable entity)
        {
            var node = Find(entity as BaseEntity);
            if (node != null) RemoveNode(node, false); // native Kill already owns ore destruction; avoid re-entering it.
            if (entity is TimedExplosive explosive && charges.TryGetValue(explosive, out var charge)) RetireCharge(explosive, charge, true);
            if (entity is LootContainer crate) { crates.Remove(crate); filledCrates.Remove(crate); }
        }
        private void RemoveNode(Node node, bool killOre = true)
        {
            if (!nodes.Remove(node.Id)) return;
            if (!ReferenceEquals(node.Ore, null) && oreNodes.TryGetValue(node.Ore, out var indexed) && ReferenceEquals(node, indexed)) oreNodes.Remove(node.Ore);
            RemoveMapMarkers(node);
            foreach (var pair in NodeChargeSnapshot(node))
            {
                RetireCharge(pair.Key, pair.Value, settings.Depletion && !pair.Value.Consumed);
                if (pair.Key != null && !pair.Key.IsDestroyed) pair.Key.Kill();
            }
            if (killOre && node.Ore != null && !node.Ore.IsDestroyed) { node.Ore.CleanupBonus(); node.Ore.Kill(); }
        }
        private const string NameMarkerPrefab = "assets/prefabs/deployable/vendingmachine/vending_mapmarker.prefab";
        private const string RadiusMarkerPrefab = "assets/prefabs/tools/map/genericradiusmarker.prefab";
        private bool WantsMapMarker(Node node)
        {
            if (!settings.MapMarkers.Enabled || node.Preview || node.Falling || node.Completing || string.IsNullOrEmpty(node.Wave) ||
                node.Ore == null || node.Ore.IsDestroyed || node.Stock == null || node.Stock.Remaining <= 0) return false;
            return node.Width == 10f ? settings.MapMarkers.ShowSmall : node.Width == 20f ? settings.MapMarkers.ShowMedium : settings.MapMarkers.ShowLarge;
        }
        private string MapMarkerLabel(Node node)
        {
            string sizeKey = node.Width == 30f ? "MapLarge" : node.Width == 20f ? "MapMedium" : "MapSmall";
            Func<string, string> label = language => string.Format(CultureInfo.InvariantCulture,
                lang.GetMessageByLanguage(sizeKey, this, language), lang.GetMessageByLanguage("Mineral." + node.Mineral, this, language), node.Width);
            return settings.MapMarkers.LabelLanguage == "bilingual" ? label("zh-CN") + " / " + label("en") : label(settings.MapMarkers.LabelLanguage);
        }
        private void RemoveMapMarkers(Node node)
        {
            var owned = new BaseEntity[] { node.NameMarker, node.RadiusMarker };
            node.NameMarker = null; node.RadiusMarker = null;
            foreach (var marker in owned)
                if (marker != null && !marker.IsDestroyed)
                    try { marker.Kill(); } catch (Exception ex) { PrintWarning("Own meteor marker cleanup failed: " + ex.Message); }
        }
        private void RefreshMapMarkers(Node node)
        {
            if (!WantsMapMarker(node)) { RemoveMapMarkers(node); return; }
            if (Time.realtimeSinceStartup < node.NextMarkerAttempt) return;
            try
            {
                var point = node.Ore.transform.position;
                string name = MapMarkerLabel(node);
                if (node.RadiusMarker == null || node.RadiusMarker.IsDestroyed)
                {
                    var entity = GameManager.server.CreateEntity(RadiusMarkerPrefab, point, Quaternion.identity);
                    node.RadiusMarker = entity as MapMarkerGenericRadius;
                    if (node.RadiusMarker == null) { if (entity != null && !entity.IsDestroyed) entity.Kill(); throw new Exception("Radius marker unavailable."); }
                    var radius = node.RadiusMarker;
                    radius.enableSaving = false; radius.OwnerID = 0; radius.radius = settings.MapMarkers.Radius; radius.alpha = settings.MapMarkers.Alpha;
                    radius.color1 = node.Width == 30f ? new Color(1f, .55f, .1f) : new Color(.2f, .75f, 1f); radius.color2 = Color.black;
                    radius.Spawn();
                    if (radius.IsDestroyed || radius.net == null) throw new Exception("Radius marker spawn failed.");
                    radius.SendUpdate();
                }
                if (node.NameMarker == null || node.NameMarker.IsDestroyed)
                {
                    var entity = GameManager.server.CreateEntity(NameMarkerPrefab, point, Quaternion.identity);
                    node.NameMarker = entity as VendingMachineMapMarker;
                    if (node.NameMarker == null) { if (entity != null && !entity.IsDestroyed) entity.Kill(); throw new Exception("Name marker unavailable."); }
                    var marker = node.NameMarker;
                    marker.enableSaving = false; marker.OwnerID = 0; marker.enabled = false; marker.markerShopName = name;
                    marker.Spawn();
                    if (marker.IsDestroyed || marker.net == null) throw new Exception("Name marker spawn failed.");
                    marker.SendNetworkUpdate();
                }
                if (node.NameMarker.markerShopName != name) { node.NameMarker.markerShopName = name; node.NameMarker.SendNetworkUpdate(); }
            }
            catch (Exception ex)
            {
                RemoveMapMarkers(node); node.NextMarkerAttempt = Time.realtimeSinceStartup + 10f;
                if (Time.realtimeSinceStartup >= node.NextMarkerWarning)
                { node.NextMarkerWarning = Time.realtimeSinceStartup + 30f; PrintWarning("Meteor map marker retry; ore retained: " + ex.Message); }
            }
        }
        [ConsoleCommand("meteor.markers")]
        private void MapMarkersCommand(ConsoleSystem.Arg arg)
        {
            if (!Admin(arg) || !ready) return;
            if (arg.Args == null || arg.Args.Length != 1 || (arg.Args[0] != "on" && arg.Args[0] != "off")) { Reply(arg, "MarkersUsage"); return; }
            settings.MapMarkers.Enabled = arg.Args[0] == "on"; SaveConfig();
            foreach (var node in nodes.Values.ToArray()) RefreshMapMarkers(node);
            Reply(arg, "MarkersSet", settings.MapMarkers.Enabled);
        }
        private static bool OreAttackPrefix(OreResourceEntity __instance, HitInfo __0)
        {
            var plugin = instance;
            var node = plugin?.Find(__instance);
            if (node == null) return true;
            // No native dispenser, weak-point bonus, health loss or finish reward in this test bench.
            plugin.RecordHit(node, __0);
            return false;
        }
        private void RecordHit(Node node, HitInfo hit)
        {
            if (hit == null) return;
            var player = hit.InitiatorPlayer;
            string tool = hit.Weapon?.GetItem()?.info?.shortname ?? "unknown";
            node.LastTool = tool; node.LastHit = hit.HitPositionWorld;
            if (player == null || !player.IsConnected || !player.IsAlive()) { node.BlockedHits++; return; }
            if (!Rules.MayMine(node.Width, tool))
            {
                node.BlockedHits++;
                // Hint only when a valid mining tool is refused by the large tier's rule.
                if (!player.IsNpc && node.Width == 30f && Rules.MayMine(10f, tool) && settings.Depletion && eventStorageReady &&
                    !node.Falling && !node.Preview && !node.Completing && !node.Settling && !node.Faulted)
                {
                    float hintTime = Time.realtimeSinceStartup;
                    if (!node.LastToolHintAt.TryGetValue(player.userID, out float lastHint) || hintTime - lastHint >= 8f)
                    { node.LastToolHintAt[player.userID] = hintTime; Say(player, "ToolTooWeak"); }
                }
                return;
            }
            if (tool == "jackhammer") node.JackhammerHits++; else node.PickHits++;
            if (!PowderAvailable(node)) { Say(player, "PowderUnavailable"); return; }
            if (!eventStorageReady || !settings.Depletion || node.Completing || node.Settling || node.Faulted || node.Falling || node.Preview) return;
            var melee = hit.Weapon as BaseMelee;
            if (melee == null || player.IsNpc || !Rules.Finite(melee.repeatDelay) || melee.repeatDelay <= 0f) return;
            float now = Time.realtimeSinceStartup;
            if (node.LastMineAt.TryGetValue(player.userID, out float last) && now - last < melee.repeatDelay * .8f) return;
            node.LastMineAt[player.userID] = now;
            var actor = TrackActor(player);
            int amount = Rules.MiningShare(node.Stock.Total, melee.repeatDelay, node.Width == 10f ? settings.SmallPickSeconds : settings.MediumPickSeconds,
                Rules.Efficiency(tool, settings.JackhammerEfficiency));
            Settle(node, actor, node.Stock.Claim(amount, false));
        }
        private static void StickPrefix(TimedExplosive __instance, BaseEntity __2)
        {
            var plugin = instance;
            if (plugin == null || __instance == null || __instance.PrefabName != C4Prefab) return;
            var node = plugin.Find(__2);
            if (node == null && __2 is TimedExplosive) node = plugin.Find(__2.GetParentEntity());
            if (node == null || plugin.charges.ContainsKey(__instance)) return;
            // Per-instance replacement; never clear prefab/shared lists or touch unrelated explosives.
            __instance.damageTypes = new List<Rust.DamageTypeEntry>();
            __instance.playerDamage = new List<Rust.DamageTypeEntry>();
            __instance.enableSaving = false;
            var creator = CreatorField.GetValue(__instance) as BasePlayer;
            var charge = new Charge { Node = node, OwnerBound = creator != null && creator.userID != 0,
                Owner = creator != null ? (ulong)creator.userID : 0, LastPosition = creator != null ? creator.transform.position : __instance.transform.position };
            plugin.IndexCharge(__instance, charge); node.AttachedC4++;
            if (!plugin.settings.Depletion) return;
            if (charge.OwnerBound) plugin.TrackActor(creator);
            int share = Rules.BlastShare(node.Stock.Total, C4Required(node));
            // The final reservation includes integer remainder; miners cannot take reserved units.
            if (node.Stock.Available <= share + node.Stock.Total % C4Required(node)) share = node.Stock.Available;
            if (!node.Completing && !node.Settling && !node.Faulted && !node.Falling && !node.Preview && plugin.eventStorageReady && charge.OwnerBound && plugin.PowderAvailable(node)) charge.ReservedAmount = node.Stock.Reserve(share);
            if (plugin.settings.Rewards && charge.OwnerBound)
            {
                var ticket = new ChargeTicket { Id = Guid.NewGuid().ToString("N"), Owner = charge.Owner, Position = charge.LastPosition, State = "Reserved" };
                charge.Ticket = ticket.Id; plugin.audit.Tickets.Add(ticket);
                if (!plugin.SaveAudit(null, ticket)) { node.Faulted = true; plugin.ReleaseReservation(charge); }
            }
            if (charge.ReservedAmount > 0)
            {
                plugin.Say(creator, plugin.settings.Rewards ? "C4Reserved" : "C4ReservedDry", charge.ReservedAmount, plugin.Text(creator, "Mineral." + node.Mineral), node.Stock.Available);
                return;
            }
            // DoStick is a prefix: wait until native attachment returns before removing excess C4.
            plugin.NextTick(() =>
            {
                try { plugin.RetireCharge(__instance, charge, true); }
                finally { if (__instance != null && !__instance.IsDestroyed) __instance.Kill(); }
            });
        }
        private static bool ExplodePrefix(TimedExplosive __instance, Vector3 __0)
        {
            var plugin = instance;
            if (plugin == null || !plugin.charges.TryGetValue(__instance, out var charge)) return true;
            var node = charge.Node;
            bool attached = node.Ore != null && !node.Ore.IsDestroyed && ReferenceEquals(__instance.GetParentEntity(), node.Ore);
            bool accepted = false;
            try
            {
                if (!plugin.settings.Depletion)
                    accepted = Rules.AcceptBlast(ref charge.Consumed, attached, charge.OwnerBound, ref node.Blasts, C4Required(node));
                else
                {
                    accepted = !charge.Consumed && attached && charge.OwnerBound && charge.ReservedAmount > 0 && !node.Completing && !node.Settling && !node.Faulted && !node.Falling && !node.Preview && plugin.eventStorageReady && plugin.PowderAvailable(node);
                    if (!charge.Consumed)
                    {
                        charge.Consumed = true;
                        if (accepted)
                        {
                            int amount = node.Stock.Claim(charge.ReservedAmount, true); charge.ReservedAmount = 0; node.Blasts++;
                            plugin.currentTicket = charge.Ticket;
                            try { plugin.Settle(node, plugin.ActorFor(charge), amount); }
                            finally { plugin.currentTicket = null; }
                        }
                        else { plugin.ReleaseReservation(charge); plugin.QueueRefund(charge); }
                    }
                }
                if (accepted && __instance.explosionEffect != null && !string.IsNullOrEmpty(__instance.explosionEffect.resourcePath))
                {
                    try { Effect.server.Run(__instance.explosionEffect.resourcePath, __0, Vector3.up); }
                    catch (Exception ex) { plugin.PrintWarning("C4 presentation failed: " + ex.Message); }
                }
            }
            catch (Exception ex)
            {
                if (plugin.settings.Depletion && node.Stock.Remaining > 0) node.Faulted = true;
                plugin.PrintWarning("C4 processing stopped: " + ex.Message);
            }
            finally { if (charge.Consumed) plugin.ConsumeChargeOwner(__instance); if (__instance != null && !__instance.IsDestroyed) __instance.Kill(); }
            return false;
        }
        // BEGIN METEOR AUDIT INDEXES
        private RecordJournal auditJournal;
        private bool auditStorageFailed;
        private readonly Dictionary<string, Receipt> receiptIndex = new Dictionary<string, Receipt>();
        private readonly Dictionary<string, ChargeTicket> ticketIndex = new Dictionary<string, ChargeTicket>();
        private readonly Dictionary<string, int> receiptPositions = new Dictionary<string, int>(), ticketPositions = new Dictionary<string, int>();
        private readonly LinkedList<Receipt> powderPending = new LinkedList<Receipt>();
        private readonly Dictionary<string, LinkedListNode<Receipt>> powderPendingNodes = new Dictionary<string, LinkedListNode<Receipt>>();
        private readonly LinkedList<ChargeTicket> refundsPending = new LinkedList<ChargeTicket>();
        private readonly Dictionary<string, LinkedListNode<ChargeTicket>> refundsPendingNodes = new Dictionary<string, LinkedListNode<ChargeTicket>>();
        // END METEOR AUDIT INDEXES
        private void ValidateAudit()
        {
            if (audit.Receipts == null || audit.Tickets == null || audit.Sequence < 0 ||
                audit.Receipts.Any(r => r == null || string.IsNullOrEmpty(r.Id) || r.Requested < 1 || r.Delivered < 0 || r.Delivered > r.Requested || !ValidPowderReceipt(r)) ||
                audit.Tickets.Any(t => t == null || string.IsNullOrEmpty(t.Id) || t.Owner == 0 || !Rules.Finite(t.Position.x) || !Rules.Finite(t.Position.y) || !Rules.Finite(t.Position.z) ||
                    !new[] { "Reserved", "RefundDue", "Settling", "Refunding", "Settled", "Refunded", "Reviewed", "Uncertain" }.Contains(t.State)))
                throw new Exception("Invalid persisted settlement record.");
        }
        private void IndexReceipt(Receipt receipt)
        {
            receiptIndex[receipt.Id] = receipt;
            if (receipt.PowderState == "Pending" && receipt.State == "Committed")
            {
                if (!powderPendingNodes.ContainsKey(receipt.Id)) powderPendingNodes.Add(receipt.Id, powderPending.AddLast(receipt));
            }
            else if (powderPendingNodes.TryGetValue(receipt.Id, out var node))
            { powderPending.Remove(node); powderPendingNodes.Remove(receipt.Id); }
        }
        private void IndexTicket(ChargeTicket ticket)
        {
            ticketIndex[ticket.Id] = ticket;
            if (ticket.State == "RefundDue")
            {
                if (!refundsPendingNodes.ContainsKey(ticket.Id)) refundsPendingNodes.Add(ticket.Id, refundsPending.AddLast(ticket));
            }
            else if (refundsPendingNodes.TryGetValue(ticket.Id, out var node))
            { refundsPending.Remove(node); refundsPendingNodes.Remove(ticket.Id); }
        }
        private void RebuildAuditIndexes()
        {
            receiptIndex.Clear(); ticketIndex.Clear(); receiptPositions.Clear(); ticketPositions.Clear(); powderPending.Clear(); powderPendingNodes.Clear(); refundsPending.Clear(); refundsPendingNodes.Clear();
            foreach (var receipt in audit.Receipts)
            {
                if (receiptIndex.ContainsKey(receipt.Id)) throw new Exception("Duplicate receipt identity.");
                receiptPositions.Add(receipt.Id, receiptPositions.Count); IndexReceipt(receipt);
            }
            foreach (var ticket in audit.Tickets)
            {
                if (ticketIndex.ContainsKey(ticket.Id)) throw new Exception("Duplicate ticket identity.");
                ticketPositions.Add(ticket.Id, ticketPositions.Count); IndexTicket(ticket);
            }
        }
        private ChargeTicket FindTicket(string id)
        { return id != null && ticketIndex.TryGetValue(id, out var ticket) ? ticket : null; }
        private void ReplayAuditRecord(string key, Newtonsoft.Json.Linq.JToken value)
        {
            var serializer = JsonSerializer.Create(SnapshotJson);
            if (key.StartsWith("r:", StringComparison.Ordinal))
            {
                var receipt = value.ToObject<Receipt>(serializer);
                if (receipt == null || key != "r:" + receipt.Id) throw new Exception("Invalid journal receipt identity.");
                if (receiptPositions.TryGetValue(receipt.Id, out int position)) audit.Receipts[position] = receipt;
                else { receiptPositions.Add(receipt.Id, audit.Receipts.Count); audit.Receipts.Add(receipt); }
                receiptIndex[receipt.Id] = receipt;
            }
            else if (key.StartsWith("t:", StringComparison.Ordinal))
            {
                var ticket = value.ToObject<ChargeTicket>(serializer);
                if (ticket == null || key != "t:" + ticket.Id) throw new Exception("Invalid journal ticket identity.");
                if (ticketPositions.TryGetValue(ticket.Id, out int position)) audit.Tickets[position] = ticket;
                else { ticketPositions.Add(ticket.Id, audit.Tickets.Count); audit.Tickets.Add(ticket); }
                ticketIndex[ticket.Id] = ticket;
            }
            else throw new Exception("Unknown audit journal record.");
        }
        private void OpenAuditJournal()
        {
            RebuildAuditIndexes();
            if (string.IsNullOrEmpty(audit.Epoch))
            {
                string journalPath = Path.Combine(Interface.Oxide.DataDirectory, Name, "settlements.journal");
                if (File.Exists(journalPath) && new FileInfo(journalPath).Length > 0) throw new Exception("Unbound audit journal; original files preserved.");
                audit.Epoch = Guid.NewGuid().ToString("N"); audit.Sequence = 0;
                // Commit the migration identity before any delta; do not derive it from imprecise save timestamps.
                AtomicWrite(Name + "/settlements", audit);
            }
            if (!Guid.TryParseExact(audit.Epoch, "N", out _)) throw new Exception("Invalid audit epoch.");
            auditJournal = new RecordJournal(Path.Combine(Interface.Oxide.DataDirectory, Name, "settlements.journal"), audit.Epoch, audit.Sequence, ReplayAuditRecord);
            ValidateAudit(); RebuildAuditIndexes();
            auditJournal.Checkpoint(WriteAuditSnapshot); // Merge recovered frames/torn tail before a new payment can start.
        }
        private void WriteAuditSnapshot(long sequence)
        {
            // Retain the newest resolved history independently of older unpaid debts.
            int receiptsToRemove = Math.Max(0, audit.Receipts.Count(ReceiptResolved) - 1000);
            if (audit.Receipts.Count > 2000) audit.Receipts.RemoveAll(r => receiptsToRemove > 0 && ReceiptResolved(r) && --receiptsToRemove >= 0);
            int ticketsToRemove = Math.Max(0, audit.Tickets.Count(TicketResolved) - 1000);
            if (audit.Tickets.Count > 2000) audit.Tickets.RemoveAll(t => ticketsToRemove > 0 && TicketResolved(t) && --ticketsToRemove >= 0);
            RebuildAuditIndexes(); audit.Sequence = sequence;
            AtomicWrite(Name + "/settlements", audit);
        }
        private static bool TicketResolved(ChargeTicket ticket)
        { return ticket.State == "Settled" || ticket.State == "Refunded" || ticket.State == "Reviewed"; }
        private void LoadAudit()
        {
            auditReady = !settings.Rewards;
            if (!settings.Rewards) return;
            try
            {
                audit = ReadSnapshot<Audit>(Name + "/settlements") ?? new Audit();
                ValidateAudit(); OpenAuditJournal();
                auditStorageFailed = false;
                auditReady = audit.Receipts.All(ReceiptCertain) && audit.Tickets.All(t => t.State != "Uncertain");
            }
            catch (Exception ex) { auditReady = false; auditStorageFailed = true; throw new Exception("Cannot read reward audit; original file preserved.", ex); }
        }
        private bool SaveAudit(Receipt receipt = null, ChargeTicket ticket = null)
        {
            if (!settings.Rewards) return true;
            if (auditStorageFailed) return false;
            try
            {
                if (receipt == null && ticket == null)
                {
                    if (auditJournal == null) WriteAuditSnapshot(audit.Sequence);
                    else auditJournal.Checkpoint(WriteAuditSnapshot, true);
                }
                else
                {
                    if (auditJournal == null) throw new Exception("Audit journal is unavailable.");
                    var values = new Dictionary<string, object>();
                    // Serialize using the existing finite Vector3 converter, never Unity's computed properties.
                    if (receipt != null) values.Add("r:" + receipt.Id, Newtonsoft.Json.Linq.JToken.Parse(JsonConvert.SerializeObject(receipt, SnapshotJson)));
                    if (ticket != null) values.Add("t:" + ticket.Id, Newtonsoft.Json.Linq.JToken.Parse(JsonConvert.SerializeObject(ticket, SnapshotJson)));
                    auditJournal.Append(values);
                    if (receipt != null) IndexReceipt(receipt);
                    if (ticket != null) IndexTicket(ticket);
                }
                return true;
            }
            catch (Exception ex) { auditReady = false; auditStorageFailed = true; PrintError("Reward audit write failed: " + ex.Message); return false; }
        }
        private void OnServerSave() => CheckpointMeteorAudit();
        private void CheckpointMeteorAudit(bool force = false)
        {
            if (!settings.Rewards || auditJournal == null || auditStorageFailed) return;
            if (!force && auditJournal.Bytes < 4L * 1024 * 1024) return;
            try { auditJournal.Checkpoint(WriteAuditSnapshot); }
            catch (Exception ex) { auditReady = false; auditStorageFailed = true; PrintError("Reward audit checkpoint failed: " + ex.Message); }
        }
        private Actor TrackActor(BasePlayer player)
        {
            ulong id = player.userID;
            if (!actors.TryGetValue(id, out var actor)) actors[id] = actor = new Actor { LastPosition = player.transform.position };
            actor.Id = id; actor.Player = player; ObserveActor(actor); return actor;
        }
        private void ObserveActor(Actor actor)
        {
            var player = actor.Player;
            if (player == null || player.IsDestroyed) return;
            if (player.IsConnected) actor.LastPosition = player.transform.position;
            if (!player.IsAlive() && !actor.Dead) actor.DeathPosition = actor.LastPosition;
            actor.Dead = !player.IsAlive();
        }
        private Actor ActorFor(Charge charge)
        {
            if (!actors.TryGetValue(charge.Owner, out var actor))
                actors[charge.Owner] = actor = new Actor { Id = charge.Owner, LastPosition = charge.LastPosition };
            var player = actor.Player;
            if ((player == null || player.IsDestroyed || player.userID != charge.Owner) && Time.realtimeSinceStartup >= actor.NextResolveAt)
            {
                actor.NextResolveAt = Time.realtimeSinceStartup + 1f;
                actor.Player = BasePlayer.FindByID(charge.Owner) ?? BasePlayer.FindSleeping(charge.Owner);
            }
            ObserveActor(actor); return actor;
        }
        private void OnPlayerConnected(BasePlayer player)
        {
            if (player != null && actors.TryGetValue(player.userID, out var actor))
            { actor.Player = player; actor.NextResolveAt = 0; ObserveActor(actor); }
        }
        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player != null && actors.TryGetValue(player.userID, out var actor)) actor.LastPosition = player.transform.position;
            UpdateTicketPositions();
        }
        private void OnPlayerDeath(BasePlayer player, HitInfo hit)
        {
            if (player != null && actors.TryGetValue(player.userID, out var actor))
            { actor.Dead = true; actor.LastPosition = actor.DeathPosition = player.transform.position; actor.Corpse = null; UpdateTicketPositions(); }
        }
        private void OnEntitySpawned(PlayerCorpse corpse)
        {
            if (corpse != null && actors.TryGetValue(corpse.playerSteamID, out var actor) && actor.Dead) actor.Corpse = corpse;
        }
        private Vector3 DeliveryPosition(Actor actor)
        {
            ObserveActor(actor);
            if (actor.Dead)
                return actor.Corpse != null && !actor.Corpse.IsDestroyed ? actor.Corpse.transform.position : actor.DeathPosition;
            return actor.LastPosition;
        }
        private void ReleaseReservation(Charge charge)
        { charge.Node.Stock?.Release(charge.ReservedAmount); charge.ReservedAmount = 0; }
        private void RetireCharge(TimedExplosive explosive, Charge charge, bool refund)
        {
            if (!charges.Remove(explosive)) return;
            ForgetChargeIndex(explosive);
            ReleaseReservation(charge);
            bool unconsumed = !charge.Consumed; charge.Consumed = true;
            if (!refund || !unconsumed || !charge.OwnerBound || !settings.Depletion) return;
            var actor = ActorFor(charge);
            if (!settings.Rewards)
            { Say(actor.Player, "RefundDry"); return; }
            QueueRefund(charge);
            ProcessRefunds();
        }
        private int PowderBudget(string mineral, float width)
            => settings.MedicinePowder.Enabled ? settings.MedicinePowder.Budgets[mineral][Tier(width)] : 0;
        private int PowderStackLimit()
        {
            try { var value = ZaoPills?.Call("ZaoPills_GetMeteorPowderStackLimit"); return value is int n && n > 0 && n <= 100000 ? n : 0; }
            catch (Exception ex) { PrintWarning("Medicine provider unavailable: " + ex.Message); return 0; }
        }
        private bool PowderAvailable(Node node) => !settings.Rewards || node.PowderTotal == 0 || PowderStackLimit() > 0;
        private static bool ReceiptCertain(Receipt receipt)
            => receipt.State == "Committed" && (string.IsNullOrEmpty(receipt.PowderState) || receipt.PowderState == "Committed" || receipt.PowderState == "Pending");
        private static bool ReceiptResolved(Receipt receipt)
            => ReceiptCertain(receipt) && receipt.PowderState != "Pending";
        private static bool ValidPowderReceipt(Receipt r)
        {
            if (r.PowderBudget == 0) return r.OreTotal == 0 && r.OreBefore == 0 && r.PowderRequested == 0 && r.PowderDelivered == 0 && string.IsNullOrEmpty(r.PowderState);
            return r.PowderBudget > 0 && r.PowderBudget <= 100000 && r.OreTotal > 0 && r.OreBefore >= 0 && (long)r.OreBefore + r.Requested <= r.OreTotal &&
                r.PowderRequested == Rules.PowderShare(r.PowderBudget, r.OreTotal, r.OreBefore, r.Delivered) && r.PowderDelivered >= 0 && r.PowderDelivered <= r.PowderRequested &&
                Rules.Finite(r.PowderPosition.x) && Rules.Finite(r.PowderPosition.y) && Rules.Finite(r.PowderPosition.z) &&
                (r.State == "Started" && string.IsNullOrEmpty(r.PowderState) || new[] { "Pending", "Started", "Committed", "Uncertain" }.Contains(r.PowderState));
        }
        private void ProcessPowderReceipt(Receipt receipt, Actor actor)
        {
            if (!auditReady || receipt.State != "Committed" || receipt.PowderState != "Pending" || PowderStackLimit() <= 0) return;
            receipt.PowderState = "Started";
            if (!SaveAudit(receipt)) { receipt.PowderState = "Pending"; return; }
            Delivery payment = DeliverItems(PowderItem, receipt.PowderRequested - receipt.PowderDelivered, actor);
            receipt.PowderDelivered += payment.Delivered;
            receipt.PowderState = payment.Uncertain ? "Uncertain" : receipt.PowderDelivered == receipt.PowderRequested ? "Committed" : "Pending";
            if (!SaveAudit(receipt) || payment.Uncertain) auditReady = false;
            if (payment.Delivered > 0) Say(actor.Player, "PowderReceived", payment.Delivered);
        }
        private void ProcessPendingPowder()
        {
            if (!settings.Rewards || !auditReady || PowderStackLimit() <= 0) return;
            int count = Math.Min(8, powderPending.Count);
            for (int i = 0; i < count && powderPending.First != null; i++)
            {
                var pending = powderPending.First; powderPending.RemoveFirst(); powderPending.AddLast(pending);
                var receipt = pending.Value;
                // Survives node cleanup/reload; original resource receipt can never be replayed.
                var actor = ActorFor(new Charge { Owner = receipt.Actor, LastPosition = receipt.PowderPosition });
                ProcessPowderReceipt(receipt, actor);
                if (!auditReady) break;
            }
        }
        private Delivery DeliverAudited(string itemName, int amount, ulong owner, Actor actor, Node node = null)
        {
            if (!auditReady || amount <= 0) return new Delivery();
            var receipt = new Receipt { Id = Guid.NewGuid().ToString("N"), Actor = owner, Item = itemName, Requested = amount, State = "Started", Ticket = currentTicket };
            if (node != null && node.PowderTotal > 0)
            {
                receipt.PowderBudget = node.PowderTotal; receipt.OreTotal = node.Stock.Total;
                receipt.OreBefore = node.Stock.Total - node.Stock.Remaining - amount;
                receipt.PowderPosition = DeliveryPosition(actor);
            }
            var ticket = FindTicket(currentTicket);
            if (ticket != null) ticket.State = itemName == "explosive.timed" ? "Refunding" : "Settling";
            audit.Receipts.Add(receipt);
            if (!SaveAudit(receipt, ticket)) { audit.Receipts.Remove(receipt); if (ticket != null) ticket.State = "RefundDue"; return new Delivery(); }
            Delivery result = DeliverItems(itemName, amount, actor);
            receipt.Delivered = result.Delivered; receipt.State = result.Uncertain ? "Uncertain" : "Committed";
            if (receipt.PowderBudget > 0)
            {
                receipt.PowderRequested = Rules.PowderShare(receipt.PowderBudget, receipt.OreTotal, receipt.OreBefore, result.Delivered);
                receipt.PowderState = result.Uncertain ? "Uncertain" : receipt.PowderRequested > 0 ? "Pending" : "Committed";
            }
            if (ticket != null) ticket.State = result.Uncertain ? "Uncertain" : result.Delivered == 0 ? "RefundDue" : itemName == "explosive.timed" ? "Refunded" : "Settled";
            if (!SaveAudit(receipt, ticket)) result.Uncertain = true;
            if (result.Uncertain) auditReady = false; // no automatic replay can mint a second reward.
            if (!result.Uncertain && receipt.PowderState == "Pending") ProcessPowderReceipt(receipt, actor);
            return result;
        }
        private Delivery DeliverItems(string itemName, int amount, Actor actor)
        {
            var result = new Delivery();
            var items = new List<Item>();
            Item active = null;
            try
            {
                bool powder = itemName == PowderItem;
                var definition = powder ? null : ItemManager.FindItemDefinition(itemName);
                int stackLimit = powder ? PowderStackLimit() : definition?.stackable ?? 0;
                if (stackLimit <= 0) return result;
                // Prepare all stacks before side effects. Honor runtime definition and container stack caps.
                int limit = stackLimit;
                var player = actor.Player;
                bool intoBag = player != null && !player.IsDestroyed && player.IsConnected && player.IsAlive();
                if (intoBag)
                {
                    foreach (var container in new[] { player.inventory.containerMain, player.inventory.containerBelt })
                        if (container != null && container.maxStackSize > 0) limit = Math.Min(limit, container.maxStackSize);
                }
                // Refuse pathological configuration before generating thousands of world entities in one attack.
                if ((long)amount > (long)limit * 256) return result;
                for (int left = amount; left > 0; )
                {
                    int part = Math.Min(left, limit);
                    var item = powder ? ZaoPills?.Call("ZaoPills_CreateMeteorPowder", part) as Item : ItemManager.CreateByName(itemName, part);
                    if (item == null) throw new Exception("Item creation failed before delivery.");
                    items.Add(item); left -= part;
                }
                Vector3 position = DeliveryPosition(actor);
                if (!Rules.Finite(position.x) || !Rules.Finite(position.y) || !Rules.Finite(position.z)) return result;
                // Nearby support surface when available; in air/water, retain the player's actual position.
                Vector3 drop = position + Vector3.up * .3f;
                int layers = LayerMask.GetMask("Terrain", "World", "Construction", "Deployed");
                if (Physics.Raycast(position + Vector3.up * 2f, Vector3.down, out RaycastHit ground, 4f, layers, QueryTriggerInteraction.Ignore))
                    drop = ground.point + Vector3.up * .3f;
                if (drop == Vector3.zero) drop += Vector3.up * .3f; // native Item.Drop deletes at zero position.
                foreach (var item in items)
                {
                    active = item; int before = item.amount;
                    if (intoBag)
                    {
                        // GiveItem may partially stack even when false: inspect the residual, not its bool alone.
                        bool given = player.inventory.GiveItem(item);
                        if (given || item.parent != null || item.amount == 0)
                        { result.Delivered += before; active = null; continue; }
                        result.Delivered += before - item.amount;
                    }
                    int rest = item.amount;
                    var world = item.Drop(drop, Vector3.zero, Quaternion.identity) as DroppedItem;
                    if (world == null || world.IsDestroyed || !ReferenceEquals(world.item, item))
                    { item.Remove(); active = null; continue; }
                    world.OwnerID = 0; world.DroppedBy = 0; // ordinary public pickup; no private claim or future copy.
                    result.Delivered += rest; active = null;
                }
            }
            catch (Exception ex)
            {
                // A native/plugin callback may have transferred an item before throwing. Quarantine ambiguity.
                if (active != null) result.Uncertain = true;
                PrintError("Settlement stopped: " + ex.Message);
            }
            finally
            {
                foreach (var item in items)
                    if (!ReferenceEquals(item, active) && item.parent == null && item.GetWorldEntity() == null) item.Remove();
            }
            return result;
        }
        private void Settle(Node node, Actor actor, int amount)
        {
            if (amount <= 0) return;
            node.Settling = true;
            try
            {
                Delivery delivered = settings.Rewards
                    ? DeliverAudited(Rules.ItemName(node.Mineral), amount, actor.Id, actor, node)
                    : new Delivery { Delivered = amount };
                if (delivered.Uncertain) { node.Faulted = true; PrintError("Node #" + node.Id + " quarantined; uncertain items must not be automatically replayed."); return; }
                node.Stock.Restore(amount - delivered.Delivered);
                if (settings.Rewards && !auditReady) node.Faulted = true;
                Say(actor.Player, settings.Rewards ? "Gathered" : "GatheredDry", delivered.Delivered, Text(actor.Player, "Mineral." + node.Mineral), node.Stock.Remaining, node.Stock.Reserved);
                if (node.Stock.Remaining == 0) CompleteNode(node);
                else UpdateWear(node);
            }
            catch (Exception ex) { node.Faulted = true; if (settings.Rewards) auditReady = false; PrintError("Settlement quarantined: " + ex.Message); }
            finally { node.Settling = false; }
        }
        private void UpdateWear(Node node)
        {
            // Match vanilla: resource fraction drives health; native stage data selects visual/collision meshes.
            // Reservations are still inside the rock until their charge actually settles.
            if (node.Ore == null || node.Ore.IsDestroyed || node.Stock == null || node.Stock.Total <= 0 || node.Stock.Remaining <= 0) return;
            ApplyWearFraction(node, (float)node.Stock.Remaining / node.Stock.Total);
        }
        private void ApplyWearFraction(Node node, float fraction)
        {
            int previous = node.Ore.GetStage();
            HealthField.SetValue(node.Ore, node.Ore.MaxHealth() * fraction);
            UpdateStageMethod.Invoke(node.Ore, null); // uses the installed prefab's thresholds, not copied constants.
            if (node.Ore.GetStage() == previous) return;
            SetScale(node.Ore, Rules.Scale(node.Width)); // retain the initial tier's absolute multiplier.
            Physics.SyncTransforms();
            ReattachAfterWear(node);
        }
        private void ReattachAfterWear(Node node)
        {
            // Native DoStick parents C4 to the ore root; stage swaps do not move that root.
            // Project only our still-attached, unconsumed charges onto the new native mesh. Keep fuse and claim.
            foreach (var pair in NodeChargeSnapshot(node).Where(p => !p.Value.Consumed))
            {
                var explosive = pair.Key;
                if (explosive == null || explosive.IsDestroyed || !ReferenceEquals(explosive.GetParentEntity(), node.Ore)) continue;
                bool found = false; RaycastHit nearest = default(RaycastHit); float distance = float.MaxValue;
                foreach (var collider in node.Ore.ResourceMeshColliders ?? new MeshCollider[0])
                {
                    if (collider == null || !collider.enabled || collider.isTrigger) continue;
                    Vector3 direction = (collider.bounds.center - explosive.transform.position).normalized;
                    if (direction.sqrMagnitude < .5f) direction = -explosive.transform.forward;
                    float span = collider.bounds.size.magnitude * 2f + 2f;
                    var ray = new Ray(explosive.transform.position - direction * span, direction);
                    if (!collider.Raycast(ray, out RaycastHit hit, span * 2f)) continue;
                    float move = (hit.point - explosive.transform.position).sqrMagnitude;
                    if (move < distance) { distance = move; nearest = hit; found = true; }
                }
                if (!found) { PrintWarning("Node #" + node.Id + " could not project attached C4 onto its worn mesh; claim/fuse unchanged."); continue; }
                explosive.transform.position = nearest.point + nearest.normal * .02f;
                explosive.transform.rotation = Quaternion.LookRotation(nearest.normal, explosive.transform.up);
                explosive.SendNetworkUpdateImmediate();
            }
            Physics.SyncTransforms();
        }
        private void CompleteNode(Node node)
        {
            if (node.Completing || node.Faulted || node.Stock.Remaining != 0 || node.Stock.Reserved != 0) return;
            node.Completing = true;
            Vector3 point = node.Ore.transform.position;
            CrateDebt debt = null;
            if (node.ContainsCrate && settings.Rewards)
            {
                debt = new CrateDebt { Id = Guid.NewGuid().ToString("N"), Position = point, Hackable = node.Width == 30f };
                eventState.OwedCrates.Add(debt);
                if (!SaveEventState()) { node.Faulted = true; return; }
            }
            // Presentation only: never invoke the native bonus resource dispenser.
            try { node.Ore.FinishBonusAssigned(); }
            catch (Exception ex) { PrintWarning("Node #" + node.Id + " finish effect failed: " + ex.Message); }
            RemoveNode(node);
            if (debt != null) FulfillCrate(debt);
            else if (node.ContainsCrate) Puts("Unpaid ore depleted; no real crate spawned.");
        }
        private static bool MarkerPrefix(HackableLockedCrate __instance)
            => instance == null || !instance.crates.ContainsKey(__instance);
        private static bool LootRefreshPrefix(LootContainer __instance)
        {
            // Initial native fill happens inside Spawn. Once born, own event boxes never refill.
            return instance == null || !instance.crates.TryGetValue(__instance, out float expires) || expires < 0f && instance.filledCrates.Add(__instance);
        }
        private object ShouldBLPopulate_Container(ulong id)
        {
            // BetterLoot uses this public hook for initial loot, reload refill and hammer refill alike.
            return crates.Any(p => p.Value >= 0f && p.Key != null && !p.Key.IsDestroyed && p.Key.net != null && p.Key.net.ID.Value == id) ? (object)false : null;
        }
        private bool LootReady()
        {
            if (BetterLoot == null) return true;
            if (!BetterLoot.IsLoaded) return false;
            var initialized = BetterLoot.GetType().GetField("Initialized", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            return initialized != null && initialized.GetValue(null) is bool value && value;
        }
        private void CreateRewardCrate(Vector3 point, bool hackable)
        {
            LootContainer crate = null;
            try
            {
                if (!LootReady()) throw new Exception("Existing loot provider not ready; no substitute loot or second reward.");
                point.y = TerrainMeta.HeightMap.GetHeight(point);
                string prefab = hackable ? "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate.prefab" : "assets/bundled/prefabs/radtown/crate_elite.prefab";
                var created = GameManager.server.CreateEntity(prefab, point + Vector3.up * .2f, Quaternion.identity);
                crate = created as LootContainer;
                if (crate == null) { if (created != null && !created.IsDestroyed) created.Kill(); throw new Exception("Unexpected reward prefab type."); }
                crates.Add(crate, -1f); // register before Spawn so marker/loot hooks recognize precisely this instance.
                crate.enableSaving = false; crate.OwnerID = 0;
                crate.minSecondsBetweenRefresh = crate.maxSecondsBetweenRefresh = 0f;
                crate.Spawn();
                if (crate.IsDestroyed || crate.inventory == null) throw new Exception("Reward crate spawn failed.");
                if (crate is HackableLockedCrate locked)
                {
                    // Local reuse of OilRigWaves.UnlockCrate's per-instance flag/API approach.
                    locked.CancelInvoke(locked.HackProgress); locked.CancelInvoke(locked.DelayedDestroy); locked.shouldDecay = false;
                    using (var flags = locked.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
                    { flags.Set(HackableLockedCrate.Flag_Hacking, false); flags.Set(HackableLockedCrate.Flag_FullyHacked, true); }
                    locked.isLootable = true; locked.SendNetworkUpdate();
                }
                // Spawn fills once through vanilla/BetterLoot; do not call SpawnLoot/PopulateLoot a second time.
                crates[crate] = Time.realtimeSinceStartup + 15f * 60f;
                TrackCrate(crate);
            }
            catch (Exception ex)
            {
                if (crate != null) RemoveCrate(crate);
                PrintError("Reward crate creation failed; journal review retained: " + ex.Message);
            }
        }
        private void RemoveCrate(LootContainer crate)
        {
            if (!crates.Remove(crate)) return;
            filledCrates.Remove(crate);
            if (crate != null && !crate.IsDestroyed) crate.Kill();
        }
        private static string Prefab(string mineral)
        {
            switch (mineral)
            {
                case "stone": return "assets/bundled/prefabs/autospawn/resource/ores/stone-ore.prefab";
                case "metal": return "assets/bundled/prefabs/autospawn/resource/ores/metal-ore.prefab";
                case "sulfur": return "assets/bundled/prefabs/autospawn/resource/ores/sulfur-ore.prefab";
                case "hqm": return "assets/bundled/prefabs/autospawn/resource/ore_hqm/hqm-ore.prefab";
                default: return null;
            }
        }
        private bool Manage(ConsoleSystem.Arg arg, out BasePlayer player)
        {
            player = arg.Player();
            if (!Rules.MayManage(player != null && player.IsAdmin, player != null && player.IsConnected, settings.Enabled, ready))
            { Reply(arg, "TestAdminRequired"); return false; }
            return true;
        }
        private static bool Number(string text, out float value)
            => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && Rules.Finite(value);
        [ConsoleCommand("meteor.node.spawn")]
        private void SpawnCommand(ConsoleSystem.Arg arg)
        {
            if (!Manage(arg, out var player)) return;
            Sweep();
            if (!Rules.MaySpawn(player.IsAdmin, player.IsConnected, player.IsAlive(), settings.Enabled, ready, nodes.Count, settings.MaxActiveNodes))
            { Reply(arg, "TestUnavailable"); return; }
            var a = arg.Args?.Select(v => v.ToString()).ToArray();
            if (a == null || a.Length != 4 || Prefab(a[0]) == null || !Number(a[1], out float width) || !Rules.ValidWidth(width) ||
                !Number(a[2], out float x) || !Number(a[3], out float z))
            { Reply(arg, "SpawnUsage"); return; }
            SpawnAt(arg, a[0], width, new Vector3(x, 0f, z));
        }
        private void SpawnAt(ConsoleSystem.Arg arg, string mineral, float width, Vector3 point, bool? avoidNaturalResources = null)
        {
            try
            {
                string problem = ValidateSite(ref point, width, avoidNaturalResources ?? settings.AvoidNaturalResources);
                if (problem != null) { Reply(arg, "Rejected", Reason(arg.Player(), problem)); return; }
                var created = GameManager.server.CreateEntity(Prefab(mineral), point, Quaternion.identity);
                var ore = created as OreResourceEntity;
                if (ore == null)
                {
                    if (created != null && !created.IsDestroyed) created.Kill();
                    throw new Exception("Native ore prefab unavailable or unexpected entity type.");
                }
                var node = new Node { Id = ++serial, Mineral = mineral, Width = width, Ore = ore, C4Count = settings.C4Counts[Tier(width)],
                    ExpireAt = Time.realtimeSinceStartup + settings.LifetimeMinutes * 60f,
                    Stock = new Stock(settings.ResourceBudgets[mineral][Tier(width)]), PowderTotal = PowderBudget(mineral, width), ContainsCrate = width != 10f };
                IndexNode(node);
                try
                {
                    ore.enableSaving = false;
                    ore.useHotspotMinigame = false;
                    var dispenser = ore.GetComponent<ResourceDispenser>();
                    if (dispenser == null) throw new Exception("ResourceDispenser missing; refuse unsafe test node.");
                    dispenser.containedItems = new List<ItemAmount>();
                    dispenser.finishBonus = new List<ItemAmount>();
                    ore.Spawn();
                    if (ore.IsDestroyed || ore.net == null) throw new Exception("Native spawn did not survive.");
                    SetScale(ore, Rules.Scale(width)); // absolute scale overwrites native 0.5..0.6 randomization.
                    Physics.SyncTransforms();
                    if (!ore.GetComponentsInChildren<Collider>().Any(c => c != null && c.enabled && !c.isTrigger))
                        throw new Exception("No active physical collider; refuse invisible/non-colliding test.");
                    Reply(arg, "Spawned", node.Id, settings.Depletion, settings.Rewards, Report(node));
                }
                catch { RemoveNode(node); throw; }
            }
            catch (Exception ex) { Reply(arg, "SpawnFailed", Reason(arg.Player(), ex.Message)); }
        }
        [ConsoleCommand("meteor.node.status")]
        private void StatusCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null && !arg.Player().IsAdmin) { Reply(arg, "AdminOnly"); return; }
            arg.ReplyWith("Enabled=" + settings.Enabled + "; ready=" + ready + "; nodes=" + nodes.Count +
                "; pendingC4=" + charges.Count(p => !p.Value.Consumed && p.Key != null && !p.Key.IsDestroyed) + "; rewards=" + (settings.Rewards ? "live" : "0") + "; depletion=" + settings.Depletion + "; crates=" + crates.Count + "; automaticWaves=" + settings.Automatic + "; oceanLevel=" + WaterSystem.OceanLevel +
                (arg.Args != null && arg.Args.Length == 1 && arg.Args[0] == "details" ? "\n" + string.Join("\n", nodes.Values.Where(n => n.Ore != null && !n.Ore.IsDestroyed).Select(Report)) : ""));
        }
        [ConsoleCommand("meteor.node.testpoint")]
        private void PointCommand(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null || !settings.Enabled || !ready || unloading)
            { Reply(arg, "ServerTestRequired"); return; }
            Sweep();
            var players = BasePlayer.activePlayerList.Where(p => p != null && !p.IsNpc && p.IsConnected).ToArray();
            if (players.Length != 1 || !players[0].IsAlive() || nodes.Count >= settings.MaxActiveNodes)
            { Reply(arg, "OneTesterRequired"); return; }
            var a = arg.Args?.Select(v => v.ToString()).ToArray();
            if (a == null || (a.Length != 4 && a.Length != 5) || Prefab(a[0]) == null ||
                !Number(a[1], out float width) || !Rules.ValidWidth(width) || !Number(a[2], out float x) || !Number(a[3], out float z) ||
                (a.Length == 5 && a[4] != "allow-natural"))
            { Reply(arg, "PointUsage"); return; }
            SpawnAt(arg, a[0], width, new Vector3(x, 0f, z), a.Length == 5 ? false : settings.AvoidNaturalResources);
        }
        [ConsoleCommand("meteor.node.testnear")]
        private void NearCommand(ConsoleSystem.Arg arg)
        {
            // Server console/RCON only. No player identity input or permissions granted to players.
            if (arg.Player() != null || !settings.Enabled || !ready || unloading)
            { Reply(arg, "ServerTestRequired"); return; }
            Sweep();
            var players = BasePlayer.activePlayerList.Where(p => p != null && !p.IsNpc && p.IsConnected).ToArray();
            if (players.Length != 1 || !players[0].IsAlive() || nodes.Count >= settings.MaxActiveNodes)
            { Reply(arg, "OnePlayerRequired"); return; }
            var a = arg.Args?.Select(v => v.ToString()).ToArray();
            float searchLimit = 560f;
            if (a == null || (a.Length < 2 || a.Length > 4) || Prefab(a[0]) == null || !Number(a[1], out float width) || !Rules.ValidWidth(width) ||
                (a.Length >= 3 && (!Number(a[2], out searchLimit) || searchLimit < 160f || searchLimit > 1000f)) || (a.Length == 4 && a[3] != "allow-natural"))
            { Reply(arg, "NearUsage"); return; }
            bool avoidNatural = a.Length == 4 ? false : settings.AvoidNaturalResources; // Explicit override retained for older diagnostic workflows.
            Vector3 origin = players[0].transform.position;
            string reason = "No nearby candidate.";
            var rejections = new Dictionary<string, int>();
            // Bounded diagnostic search, closest ring first; never relax the site safety checks.
            for (float radius = 160f; radius <= searchLimit; radius += 40f)
            {
                for (int i = 0; i < 24; i++)
                {
                    double angle = i * Math.PI / 12d;
                    var point = origin + new Vector3((float)Math.Sin(angle) * radius, 0, (float)Math.Cos(angle) * radius);
                    reason = ValidateSite(ref point, width, avoidNatural);
                    if (reason != null)
                    {
                        rejections[reason] = rejections.TryGetValue(reason, out int count) ? count + 1 : 1;
                        continue;
                    }
                    SpawnAt(arg, a[0], width, point, avoidNatural);
                    var node = nodes.Values.FirstOrDefault(n => n.Ore != null && !n.Ore.IsDestroyed && n.Ore.transform.position == point);
                    if (node != null)
                    {
                        string[] directions = { "north", "northeast", "east", "southeast", "south", "southwest", "west", "northwest" };
                        int direction = (int)Math.Round(i * 8d / 24d) % 8;
                        Reply(arg, "NearbyCreated", node.Id, Text(arg.Player(), "Direction." + directions[direction]), radius, Vec(point), Report(node));
                    }
                    return;
                }
            }
            Reply(arg, "NearbyFailed", searchLimit, string.Join("; ", rejections.Select(p => Reason(arg.Player(), p.Key) + "=" + p.Value)));
        }
        private string ValidateSite(ref Vector3 point, float width, bool avoidNaturalResources = true)
        {
            float radius = Rules.Radius(width);
            if (TerrainMeta.HeightMap == null || TerrainMeta.WaterMap == null || TerrainMeta.Path == null || settings.AllowRivers && TerrainMeta.TopologyMap == null) return "Terrain metadata unavailable.";
            Vector3 min = TerrainMeta.Position, max = TerrainMeta.Max;
            if (point.x - radius <= min.x || point.z - radius <= min.z || point.x + radius >= max.x || point.z + radius >= max.z)
                return "Footprint outside map bounds.";
            point.y = TerrainMeta.HeightMap.GetHeight(point);
            // Nine samples over the enclosing square; allowed height variation stays within the scaled mesh burial depth.
            float groundTolerance = Math.Max(4f, width / 6f);
            for (int ix = -1; ix <= 1; ix++) for (int iz = -1; iz <= 1; iz++)
            {
                var sample = point + new Vector3(ix * radius, 0, iz * radius);
                float y = TerrainMeta.HeightMap.GetHeight(sample);
                if (!Rules.Finite(y)) return "Terrain height unavailable.";
                int topology = settings.AllowRivers ? TerrainMeta.TopologyMap.GetTopology(sample) : 0;
                bool river = (topology & (TerrainTopology.RIVER | TerrainTopology.RIVERSIDE)) != 0;
                bool oceanArea = (topology & (TerrainTopology.OCEAN | TerrainTopology.OFFSHORE)) != 0;
                if (!Rules.WaterAllowed(y, TerrainMeta.WaterMap.GetHeight(sample), WaterSystem.OceanLevel, settings.AllowRivers, river, oceanArea))
                    return "Footprint intersects disallowed water (ocean/lake).";
                if (Math.Abs(y - point.y) > groundTolerance) return "Test footprint crosses uneven terrain.";
            }
            if (OverlapsNoBuild(point, width)) return "Footprint intersects a native no-build volume.";
            foreach (var entity in SiteCandidates(point, radius))
            {
                if (entity == null || entity.IsDestroyed || entity is BasePlayer || ignoredSiteOre.Contains(entity)) continue;
                bool owned = entity is BuildingBlock || entity.OwnerID != 0;
                bool vehicle = entity is BaseVehicle, resource = avoidNaturalResources && entity is ResourceEntity;
                if (!owned && !vehicle && !resource) continue;
                Bounds occupied = CurrentSiteBounds(entity);
                if (entity is BaseVehicle && occupied.max.y >= point.y - 3f && occupied.min.y <= point.y + width * 1.2f && Gap(point, occupied, radius) < 3f)
                    return "Vehicle inside landing footprint.";
                if ((entity is BuildingBlock || entity.OwnerID != 0) && Gap(point, occupied, radius) < settings.BuildingGap)
                    return "Less than 100 m from building/owned entity boundary.";
                if (avoidNaturalResources && entity is ResourceEntity && Gap(point, occupied, radius) < 5f)
                    return "Test footprint overlaps an existing resource entity.";
            }
            foreach (var player in BasePlayer.activePlayerList.Concat(BasePlayer.sleepingPlayerList))
                if (player != null && player.transform.position.y >= point.y - 3f && player.transform.position.y <= point.y + width * 1.2f &&
                    new Vector2(player.transform.position.x - point.x, player.transform.position.z - point.z).magnitude < radius + 5f)
                    return "Player/sleeper inside test footprint; move everyone outside first.";
            foreach (var node in nodes.Values)
                if (Gap(point, new Bounds(node.Ore.transform.position, Vector3.zero), radius + Rules.Radius(node.Width) + 5f) < 0f)
                    return "Overlapping test node.";
            return null;
        }
        private static bool OverlapsNoBuild(Vector3 point, float width)
        {
            // Native Prevent Building colliders define the protected area; no monument-distance buffer.
            // The capsule encloses the full rock footprint and above-ground height, including trigger volumes.
            return Physics.CheckCapsule(point + Vector3.up * .5f, point + Vector3.up * (width * 1.2f),
                Rules.Radius(width), Rust.Layers.Mask.Prevent_Building, QueryTriggerInteraction.Collide);
        }
        private static float Gap(Vector3 point, Bounds bounds, float radius)
            => Rules.EdgeGap(point.x, point.z, bounds.min.x, bounds.max.x, bounds.min.z, bounds.max.z, radius);
        /* Local adaptation of EntityScaleManager.SetEntityScale; pinned source in NOTICE.
         * MIT License -- Copyright (c) 2021 WhiteThunder
         *
         * Permission is hereby granted, free of charge, to any person obtaining a copy
         * of this software and associated documentation files (the "Software"), to deal
         * in the Software without restriction, including without limitation the rights
         * to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
         * copies of the Software, and to permit persons to whom the Software is
         * furnished to do so, subject to the following conditions:
         *
         * The above copyright notice and this permission notice shall be included in all
         * copies or substantial portions of the Software.
         *
         * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
         * IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
         * FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
         * AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
         * LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
         * OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
         * SOFTWARE.
         */
        private static void SetScale(BaseEntity entity, float scale)
        {
            entity.transform.localScale = Vector3.one * scale;
            entity.networkEntityScale = true;
            entity.SendNetworkUpdateImmediate();
        }
        private bool Select(ConsoleSystem.Arg arg, out Node node)
        {
            node = null;
            if (!Manage(arg, out var player)) return false;
            if (arg.Args == null || arg.Args.Length < 1 || !int.TryParse(arg.Args[0].ToString(), out int id) || !nodes.TryGetValue(id, out node) || node.Ore == null || node.Ore.IsDestroyed)
            { Reply(arg, "UnknownNode"); return false; }
            return true;
        }
        private static string Vec(Vector3 v) => string.Format(CultureInfo.InvariantCulture, "({0:F2},{1:F2},{2:F2})", v.x, v.y, v.z);
        private string Report(Node node)
        {
            var ore = node.Ore;
            var colliders = ore.GetComponentsInChildren<Collider>().Where(c => c != null && c.enabled && !c.isTrigger).ToArray();
            var bounds = new Bounds(ore.transform.position, Vector3.zero);
            foreach (var c in colliders) bounds.Encapsulate(c.bounds);
            return "#" + node.Id + " " + node.Mineral + "/" + node.Width.ToString(CultureInfo.InvariantCulture) +
                "m target; mapMarkers=" + ((node.NameMarker != null && !node.NameMarker.IsDestroyed ? 1 : 0) + (node.RadiusMarker != null && !node.RadiusMarker.IsDestroyed ? 1 : 0)) + "; mapLabel=" + (node.NameMarker != null && !node.NameMarker.IsDestroyed ? node.NameMarker.markerShopName : "none") + "; stage=" + ore.GetStage() + "; localScale=" + Vec(ore.transform.localScale) +
                "; scalePacket=" + ore.networkEntityScale + "; serverColliderBounds=" + Vec(bounds.size) +
                "; colliders=" + colliders.Length + "; pick=" + node.PickHits + "; jackhammer=" + node.JackhammerHits +
                "; blocked=" + node.BlockedHits + "; C4 attached=" + node.AttachedC4 + "; valid dry blasts=" + node.Blasts +
                "/" + C4Required(node) + "; lastTool=" + node.LastTool + "; lastHit=" + Vec(node.LastHit) +
                "; lifetimeLeft=" + Math.Max(0f, node.ExpireAt - Time.realtimeSinceStartup).ToString("F0", CultureInfo.InvariantCulture) + "s; rewards=" + settings.Rewards + "; powderTotal=" + node.PowderTotal + "; stock=" + node.Stock.Remaining + "/" + node.Stock.Total + "; reserved=" + node.Stock.Reserved + "; faulted=" + node.Faulted + "; falling=" + node.Falling + "; preview=" + node.Preview + "; point=" + Vec(ore.transform.position);
        }
        [ConsoleCommand("meteor.node.list")]
        private void ListCommand(ConsoleSystem.Arg arg)
        {
            if (!Manage(arg, out var player)) return;
            Sweep(); arg.ReplyWith(nodes.Count == 0 ? Text(arg.Player(), "NoNodes") : string.Join("\n", nodes.Values.Select(Report)));
        }
        [ConsoleCommand("meteor.node.inspect")]
        private void InspectCommand(ConsoleSystem.Arg arg) { if (Select(arg, out var node)) arg.ReplyWith(Report(node)); }
        [ConsoleCommand("meteor.node.stage")]
        private void StageCommand(ConsoleSystem.Arg arg)
        {
            if (!Select(arg, out var node)) return;
            if (arg.Args.Length != 2 || !Number(arg.Args[1].ToString(), out float fraction) || !Rules.ValidFraction(fraction))
            { Reply(arg, "StageUsage"); return; }
            ApplyWearFraction(node, fraction);
            arg.ReplyWith(Report(node));
        }
        [ConsoleCommand("meteor.node.probe")]
        private void ProbeCommand(ConsoleSystem.Arg arg)
        {
            if (!Select(arg, out var node)) return;
            var ray = arg.Player().eyes.HeadRay();
            if (!Physics.Raycast(ray, out RaycastHit hit, 200f, ~0, QueryTriggerInteraction.Ignore))
            { Reply(arg, "NoRayHit"); return; }
            bool same = ReferenceEquals(hit.collider.GetComponentInParent<OreResourceEntity>(), node.Ore);
            arg.ReplyWith("First server ray hit selected ore=" + same + "; distance=" + hit.distance.ToString("F2", CultureInfo.InvariantCulture) + "; point=" + Vec(hit.point));
        }
        [ConsoleCommand("meteor.node.clear")]
        private void ClearCommand(ConsoleSystem.Arg arg)
        {
            if (!Manage(arg, out var player)) return;
            if (arg.Args == null || arg.Args.Length != 1) { Reply(arg, "ClearUsage"); return; }
            if (arg.Args[0] == "all") { foreach (var node in nodes.Values.ToArray()) RemoveNode(node); foreach (var crate in crates.Keys.ToArray()) RemoveCrate(crate); Reply(arg, "AllCleared"); }
            else if (Select(arg, out var node)) { RemoveNode(node); Reply(arg, "NodeCleared"); }
        }
        // Full event orchestration. Native ore/settlement implementation above derives from the accepted bench.
        private sealed partial class Settings
        {
            public bool Automatic = false;
            public int MinimumMeteors = 7, MaximumMeteors = 10;
            public float MinimumIntervalMinutes = 90f, MaximumIntervalMinutes = 120f;
            public float WarningSeconds = 300f, LaunchSpacingSeconds = 3f, FlightSeconds = 8f;
            public float FlightHeight = 250f, FlightTravel = 300f;
            public float BuildingGap = 100f, RoadGap = 15f, NodeGap = 30f;
            public int SearchAttempts = 12000, CandidatesPerTick = 64;
            public float RetryMinutes = 10f;
            public bool AvoidNaturalResources = false;
            public bool AllowRivers = true;
            public MapMarkerSettings MapMarkers = new MapMarkerSettings();
            public int[] C4Counts = { 5, 10, 15 };
            public Dictionary<string, int> MineralWeights = new Dictionary<string, int> { ["stone"] = 25, ["metal"] = 35, ["sulfur"] = 30, ["hqm"] = 10 };
            public Dictionary<string, int[]> ResourceBudgets = new Dictionary<string, int[]> {
                ["stone"] = new[] { 200000, 400000, 600000 }, ["metal"] = new[] { 135000, 270000, 400000 },
                ["sulfur"] = new[] { 200000, 400000, 600000 }, ["hqm"] = new[] { 2500, 5000, 7500 } };
            // Optional plan replaces the default tier/box distribution. Coordinates may be omitted for random selection.
            public List<PointOverride> Points = new List<PointOverride>();
            public int? FixedPointSeed, FixedPointSize;
            public string FixedPointWipe;
            public MedicinePowderSettings MedicinePowder = new MedicinePowderSettings();
        }
        private sealed class MedicinePowderSettings
        {
            // The approved amounts live only in JSON tables. Older configurations remain opt-in.
            public bool Enabled = false;
            public Dictionary<string, int[]> Budgets = new Dictionary<string, int[]>();
        }
        private sealed class MapMarkerSettings
        {
            public bool Enabled = true, ShowSmall = false, ShowMedium = true, ShowLarge = true;
            public float Radius = .18f, Alpha = .65f;
            public string LabelLanguage = "bilingual";
        }
        private sealed class PointOverride { public string Mineral; public int Width = 10; public bool ContainsCrate; public float? X, Z; }
        private sealed class PointPlan
        {
            public string Mineral, State = "Planned";
            public float Width;
            public Vector3 Landing, Start;
            public bool ContainsCrate, Fixed;
            public double LaunchUtc;
        }
        private sealed class EventState
        {
            public int Seed, Size;
            public double Created, NextUtc, DueUtc;
            public string Phase = "Idle", Wave;
            public bool Preview;
            public List<PointPlan> Points = new List<PointPlan>();
            public List<CrateRecord> Crates = new List<CrateRecord>();
            public List<CrateDebt> OwedCrates = new List<CrateDebt>();
        }
        private sealed class CrateRecord { public ulong Net; public string Prefab, Debt; public Vector3 Position; public double Expires; public bool Opened; }
        private sealed class CrateDebt { public string Id, State = "Pending"; public Vector3 Position; public bool Hackable; public int Attempts; public double RetryUtc; }
        private sealed class ChargeTicket { public string Id, State; public ulong Owner; public Vector3 Position; }
        private struct Corridor { public Vector3 A, B; }
        [PluginReference] private Plugin ZoneManager;
        private EventState eventState = new EventState();
        private BaseEntity[] siteEntities;
        private readonly HashSet<BaseEntity> ignoredSiteOre = new HashSet<BaseEntity>();
        private readonly List<Corridor> roads = new List<Corridor>();
        private readonly List<Bounds> zones = new List<Bounds>();
        // BEGIN METEOR PLANNING STATE
        private SiteGrid planningGrid;
        private bool selectingPlannedSite, planningScheduled;
        private int planningQuota, planningFrame = int.MinValue;
        private readonly System.Diagnostics.Stopwatch planningClock = new System.Diagnostics.Stopwatch();
        private double planningMaxSliceMs;
        private int planningSlices;
        // END METEOR PLANNING STATE
        private sealed class SiteGrid
        {
            private const float Cell = 128f;
            private readonly BaseEntity[] source;
            private readonly Dictionary<long, List<BaseEntity>> cells = new Dictionary<long, List<BaseEntity>>();
            private readonly List<BaseEntity> moving = new List<BaseEntity>(), candidates = new List<BaseEntity>();
            private readonly HashSet<BaseEntity> seen = new HashSet<BaseEntity>();
            private int cursor;
            public bool Complete => cursor >= source.Length;
            public SiteGrid(BaseEntity[] entities) { source = entities ?? Array.Empty<BaseEntity>(); }
            private static long Key(int x, int z) { return ((long)x << 32) | (uint)z; }
            public void BuildOne()
            {
                if (Complete) return;
                var entity = source[cursor++];
                if (entity == null || entity.IsDestroyed) return;
                // Only root building/resource entities enter the provisional grid. Vehicles and movable/owned
                // deployables retain live bounds checks. Final launch/landing never use this planning cache.
                if (!(entity is BuildingBlock) && !(entity is ResourceEntity) || entity.GetParentEntity() != null)
                { moving.Add(entity); return; }
                Bounds bounds = entity.WorldSpaceBounds().ToBounds();
                if (!Rules.Finite(bounds.min.x) || !Rules.Finite(bounds.max.x) || !Rules.Finite(bounds.min.z) || !Rules.Finite(bounds.max.z) ||
                    Math.Abs(bounds.min.x) > 100000f || Math.Abs(bounds.max.x) > 100000f || Math.Abs(bounds.min.z) > 100000f || Math.Abs(bounds.max.z) > 100000f)
                { moving.Add(entity); return; }
                int minX = (int)Math.Floor(bounds.min.x / Cell), maxX = (int)Math.Floor(bounds.max.x / Cell);
                int minZ = (int)Math.Floor(bounds.min.z / Cell), maxZ = (int)Math.Floor(bounds.max.z / Cell);
                if (maxX < minX || maxZ < minZ || (long)(maxX - minX + 1) * (maxZ - minZ + 1) > 64)
                { moving.Add(entity); return; }
                for (int x = minX; x <= maxX; x++) for (int z = minZ; z <= maxZ; z++)
                {
                    long key = Key(x, z);
                    if (!cells.TryGetValue(key, out var entries)) cells.Add(key, entries = new List<BaseEntity>());
                    entries.Add(entity);
                }
            }
            public IEnumerable<BaseEntity> Query(Vector3 point, float clearance)
            {
                if (!Complete || !Rules.Finite(point.x) || !Rules.Finite(point.z) || !Rules.Finite(clearance) || clearance < 0f || clearance > 4096f || Math.Abs(point.x) > 100000f || Math.Abs(point.z) > 100000f) return source;
                candidates.Clear(); seen.Clear();
                int minX = (int)Math.Floor((point.x - clearance) / Cell), maxX = (int)Math.Floor((point.x + clearance) / Cell);
                int minZ = (int)Math.Floor((point.z - clearance) / Cell), maxZ = (int)Math.Floor((point.z + clearance) / Cell);
                for (int x = minX; x <= maxX; x++) for (int z = minZ; z <= maxZ; z++)
                    if (cells.TryGetValue(Key(x, z), out var entries))
                        foreach (var entity in entries) if (seen.Add(entity)) candidates.Add(entity);
                foreach (var entity in moving) if (seen.Add(entity)) candidates.Add(entity);
                return candidates;
            }
        }
        // BEGIN METEOR LIVE SAFETY
        // This memo exists only during one synchronous, read-only launch validation. Never reuse across frames/spawns.
        private const int MaximumSafetyBounds = 65536;
        private Dictionary<BaseEntity, Bounds> safetyBounds;
        private int launchSafetyBoundsReads;
        private double maximumLaunchSafetyMs;
        private Bounds CurrentSiteBounds(BaseEntity entity)
        {
            if (safetyBounds != null && safetyBounds.TryGetValue(entity, out var cached)) return cached;
            Bounds bounds = entity.WorldSpaceBounds().ToBounds();
            if (safetyBounds != null)
            {
                launchSafetyBoundsReads++;
                if (safetyBounds.Count < MaximumSafetyBounds) safetyBounds.Add(entity, bounds);
            }
            return bounds;
        }
        // END METEOR LIVE SAFETY
        private IEnumerable<BaseEntity> SiteCandidates(Vector3 point, float radius)
        {
            if (selectingPlannedSite && planningGrid != null && planningGrid.Complete)
                return planningGrid.Query(point, radius + Math.Max(5f, settings.BuildingGap));
            return siteEntities ?? BaseNetworkable.serverEntities.OfType<BaseEntity>();
        }
        private int searchAttempts, planningIndex;
        private readonly Dictionary<string, int> rejectedSites = new Dictionary<string, int>();

        private bool processingRefunds, eventLoaded, eventStorageReady = true;
        private string currentTicket, currentCrateDebt;
        private const string ImpactEffect = "assets/bundled/prefabs/fx/explosions/explosion_01.prefab";
        private double Now => (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        private static int Tier(float width) => width == 10f ? 0 : width == 20f ? 1 : 2;
        private static int C4Required(Node node) => node.C4Count > 0 ? node.C4Count : Rules.RequiredC4(node.Width);
        private void ValidateEventConfig()
        {
            if (settings.MinimumMeteors < 4 || settings.MaximumMeteors < settings.MinimumMeteors || settings.MaximumMeteors > settings.MaxActiveNodes ||
                settings.MinimumIntervalMinutes < 10f || settings.MaximumIntervalMinutes < settings.MinimumIntervalMinutes || settings.MaximumIntervalMinutes > 1440f ||
                !Rules.Finite(settings.MinimumIntervalMinutes) || !Rules.Finite(settings.MaximumIntervalMinutes) ||
                !Rules.Finite(settings.WarningSeconds) || settings.WarningSeconds < 1f || settings.WarningSeconds > 600f ||
                !Rules.Finite(settings.LaunchSpacingSeconds) || settings.LaunchSpacingSeconds < .5f || settings.LaunchSpacingSeconds > 30f ||
                !Rules.Finite(settings.FlightSeconds) || settings.FlightSeconds < 2f || settings.FlightSeconds > 30f ||
                !Rules.Finite(settings.FlightHeight) || settings.FlightHeight < 80f || settings.FlightHeight > 500f ||
                !Rules.Finite(settings.FlightTravel) || settings.FlightTravel < 50f || settings.FlightTravel > 1000f ||
                !Rules.Finite(settings.BuildingGap) || settings.BuildingGap < 100f ||
                !Rules.Finite(settings.RoadGap) || settings.RoadGap < 5f || !Rules.Finite(settings.NodeGap) || settings.NodeGap < 0f ||
                settings.SearchAttempts < 100 || settings.SearchAttempts > 100000 || settings.CandidatesPerTick < 1 || settings.CandidatesPerTick > 128 ||
                !Rules.Finite(settings.RetryMinutes) || settings.RetryMinutes < 1f || settings.RetryMinutes > 120f ||
                settings.C4Counts == null || settings.C4Counts.Length != 3 || settings.C4Counts[0] < 1 || settings.C4Counts[1] < 1 || settings.C4Counts[2] < 15 || settings.C4Counts.Any(n => n > 100) ||
                settings.MapMarkers == null || !Rules.Finite(settings.MapMarkers.Radius) || settings.MapMarkers.Radius <= 0f || settings.MapMarkers.Radius > 2f ||
                !Rules.Finite(settings.MapMarkers.Alpha) || settings.MapMarkers.Alpha < 0f || settings.MapMarkers.Alpha > 1f ||
                !new[] { "bilingual", "en", "zh", "zh-CN" }.Contains(settings.MapMarkers.LabelLanguage) ||
                settings.MedicinePowder == null || settings.MedicinePowder.Budgets == null || settings.Points == null || settings.MineralWeights == null || settings.ResourceBudgets == null)
                throw new Exception("Invalid event configuration; no rewrite or automatic start.");
            if (settings.Points != null && settings.Points.Any(p => p?.X != null) && !FixedPointsMatch())
                PrintWarning("Fixed meteor coordinates belong to an unknown/different map; current-world safe random placement will be used.");
            string[] minerals = { "stone", "metal", "sulfur", "hqm" };
            foreach (var key in minerals)
                if (!settings.MineralWeights.TryGetValue(key, out int weight) || weight < 0 || weight > 100000 ||
                    !settings.ResourceBudgets.TryGetValue(key, out var budgets) || budgets == null || budgets.Length != 3 || budgets.Where((n, i) => n < settings.C4Counts[i] || n > 2000000).Any())
                    throw new Exception("Invalid weights/resource budgets for " + key);
            if (settings.MedicinePowder.Enabled || settings.MedicinePowder.Budgets.Count > 0)
            {
                if (settings.MedicinePowder.Budgets.Count != minerals.Length || settings.MedicinePowder.Budgets.Keys.Any(key => !minerals.Contains(key)) ||
                    minerals.Any(key => !settings.MedicinePowder.Budgets.TryGetValue(key, out var budget) || budget == null || budget.Length != 3 || budget.Any(n => n < 0 || n > 100000)))
                    throw new Exception("Invalid MedicinePowder budgets; requires all four minerals with three nonnegative totals.");
            }
            if (settings.MineralWeights.Count != minerals.Length || settings.MineralWeights.Keys.Any(key => !minerals.Contains(key))) throw new Exception("Unknown mineral weight key.");
            if (settings.MineralWeights.Values.Sum() <= 0) throw new Exception("All mineral weights are zero.");
            if (settings.Points.Count > 0 && (settings.Points.Count < 4 || settings.Points.Count > settings.MaxActiveNodes)) throw new Exception("Custom Points requires 4..node-cap entries.");
            foreach (var point in settings.Points)
                if (point == null || !Rules.ValidWidth(point.Width) || point.Mineral != null && Prefab(point.Mineral) == null ||
                    point.X.HasValue != point.Z.HasValue || point.X.HasValue && (!Rules.Finite(point.X.Value) || !Rules.Finite(point.Z.Value)))
                    throw new Exception("Invalid per-point override.");
            if (settings.Automatic && (!settings.Depletion || !settings.Rewards)) throw new Exception("Automatic paid events require depletion and rewards.");
        }
        private void LoadEventState()
        {
            var loaded = ReadSnapshot<EventState>(Name + "/event") ?? new EventState();
            double created = (SaveRestore.SaveCreatedTime.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            bool sameAuditWorld = audit.Created <= 0d || audit.Seed == ConVar.Server.seed && audit.Size == ConVar.Server.worldsize && Math.Abs(audit.Created - created) <= 2d;
            if (!sameAuditWorld)
            {
                AtomicWrite(Name + "/archive/settlements-" + ((long)audit.Created).ToString(CultureInfo.InvariantCulture), audit);
                audit = new Audit { Epoch = Guid.NewGuid().ToString("N") };
                AtomicWrite(Name + "/settlements", audit); OpenAuditJournal(); auditReady = true; // Wipe never pays old-world refunds into the new economy.
            }
            audit.Seed = ConVar.Server.seed; audit.Size = ConVar.Server.worldsize; audit.Created = created;
            bool sameWorld = loaded.Seed == ConVar.Server.seed && loaded.Size == ConVar.Server.worldsize && Math.Abs(loaded.Created - created) <= 2d;
            eventState = sameWorld ? loaded : new EventState { Seed = ConVar.Server.seed, Size = ConVar.Server.worldsize, Created = created };
            if (eventState.Points == null || eventState.Crates == null || eventState.OwedCrates == null || !Rules.Finite((float)eventState.NextUtc) || eventState.NextUtc < 0d || eventState.NextUtc > 253402300000d)
                throw new Exception("Invalid persisted event state.");
            // Ore and projectiles do not survive restart; never recreate a previously paid stock.
            foreach (var ticket in audit.Tickets.Where(t => t.State == "Reserved")) ticket.State = "RefundDue";
            foreach (var ticket in audit.Tickets.Where(t => t.State == "Settling" || t.State == "Refunding"))
            { ticket.State = "Uncertain"; auditReady = false; }
            if (!sameWorld && loaded.Created > 0d)
            { PrintWarning("New save detected: old schedules/crate records discarded; uncertain settlements are not replayed."); }
            foreach (var record in eventState.Crates.ToArray())
            {
                var crate = BaseNetworkable.serverEntities.OfType<LootContainer>().FirstOrDefault(c => c != null && !c.IsDestroyed && c.net != null && c.net.ID.Value == record.Net && c.PrefabName == record.Prefab);
                if (crate == null || record.Expires <= Now)
                {
                    if (crate == null && record.Expires > Now && !record.Opened)
                    { var missing = eventState.OwedCrates.FirstOrDefault(d => d.Id == record.Debt); if (missing != null) missing.State = "Review"; }
                    eventState.Crates.Remove(record); if (crate != null) crate.Kill(); continue;
                }
                crates[crate] = Time.realtimeSinceStartup + (float)(record.Expires - Now); filledCrates.Add(crate);
            }
            foreach (var debt in eventState.OwedCrates.Where(d => d.State == "Creating"))
                debt.State = eventState.Crates.Any(c => c.Debt == debt.Id) ? "Done" : "Review";
            // Restart never launches catch-up waves or shortens the full warning.
            eventState.Phase = "Idle"; eventState.Points.Clear();
            if (eventState.NextUtc <= Now + settings.WarningSeconds) eventState.NextUtc = Now + RandomInterval();
            if (!SaveAudit() || !SaveEventState()) throw new Exception("Cannot save recovery state.");
            eventLoaded = true;
        }
        private double RandomInterval() => UnityEngine.Random.Range(settings.MinimumIntervalMinutes, settings.MaximumIntervalMinutes) * 60d;
        private bool SaveEventState()
        {
            try { AtomicWrite(Name + "/event", eventState); return true; }
            catch (Exception ex) { eventStorageReady = false; settings.Automatic = false; PrintError("Event storage failed; automatic start closed: " + ex.Message); return false; }
        }
        private void TrackCrate(LootContainer crate)
        {
            var record = new CrateRecord { Net = crate.net.ID.Value, Prefab = crate.PrefabName, Debt = currentCrateDebt, Position = crate.transform.position, Expires = Now + 900d };
            eventState.Crates.Add(record); SaveEventState();
            // Independent fallback also survives a permanent plugin unload, without generating anything new.
            crate.Invoke(() => { if (crate != null && !crate.IsDestroyed) crate.Kill(); }, 900f);
        }
        private void QueueRefund(Charge charge)
        {
            if (!settings.Rewards || string.IsNullOrEmpty(charge.Ticket)) return;
            var ticket = FindTicket(charge.Ticket);
            if (ticket == null || ticket.State != "Reserved") return;
            ticket.Position = DeliveryPosition(ActorFor(charge)); ticket.State = "RefundDue"; SaveAudit(null, ticket);
        }
        private void ProcessRefunds()
        {
            if (!settings.Rewards || !auditReady || processingRefunds) return;
            processingRefunds = true;
            try
            {
                int count = Math.Min(8, refundsPending.Count);
                for (int i = 0; i < count && refundsPending.First != null; i++)
                {
                    var pending = refundsPending.First; refundsPending.RemoveFirst(); refundsPending.AddLast(pending);
                    var ticket = pending.Value;
                    var actor = ActorFor(new Charge { Owner = ticket.Owner, LastPosition = ticket.Position, OwnerBound = true });
                    currentTicket = ticket.Id;
                    DeliverAudited("explosive.timed", 1, ticket.Owner, actor);
                    currentTicket = null;
                    if (!auditReady) break;
                }
            }
            finally { currentTicket = null; processingRefunds = false; }
        }
        private void RefreshScene()
        {
            siteEntities = BaseNetworkable.serverEntities.OfType<BaseEntity>().Where(e => e != null && !e.IsDestroyed && !(e is BasePlayer) && (e is BuildingBlock || e is BaseVehicle || e.OwnerID != 0 || settings.AvoidNaturalResources && e is ResourceEntity)).ToArray();
            roads.Clear(); zones.Clear();
            foreach (string name in new[] { "Roads", "Rails" })
            {
                var list = typeof(TerrainPath).GetField(name, Members)?.GetValue(TerrainMeta.Path) as IEnumerable<PathList>;
                if (list == null) throw new Exception("Cannot inspect road/rail paths.");
                foreach (var path in list)
                {
                    var points = path?.Path?.Points;
                    if (points == null) continue;
                    for (int i = 1; i < points.Length; i++) roads.Add(new Corridor { A = points[i - 1], B = points[i] });
                }
            }
            if (ZoneManager != null && ZoneManager.IsLoaded)
            {
                var ids = ZoneManager.Call("GetZoneIDs") as string[];
                if (ids == null) throw new Exception("Cannot inspect existing activity zones.");
                foreach (var id in ids)
                {
                    object p = ZoneManager.Call("GetZoneLocation", id), size = ZoneManager.Call("GetZoneSize", id), radius = ZoneManager.Call("GetZoneRadius", id);
                    if (!(p is Vector3 location)) throw new Exception("Invalid zone location.");
                    var extent = size is Vector3 v && v.sqrMagnitude > 0f ? Vector3.one * v.magnitude : Vector3.one * (Convert.ToSingle(radius ?? 0f) * 2f);
                    zones.Add(new Bounds(location, extent));
                }
            }
        }
        public static float SegmentDistance(Vector3 point, Vector3 a, Vector3 b)
        {
            float dx = b.x - a.x, dz = b.z - a.z, length = dx * dx + dz * dz;
            float t = length <= 0f ? 0f : Math.Max(0f, Math.Min(1f, ((point.x - a.x) * dx + (point.z - a.z) * dz) / length));
            float x = point.x - a.x - dx * t, z = point.z - a.z - dz * t;
            return (float)Math.Sqrt(x * x + z * z);
        }
        private string ValidateEventSite(ref Vector3 point, float width, bool ignoreOldNodes = false, PointPlan selected = null)
        {
            // The previous wave may occupy a candidate until the actual next launch; do not clear it on warning.
            var hidden = ignoreOldNodes ? nodes.Values.Where(n => n.Wave != eventState.Wave).ToArray() : Array.Empty<Node>();
            foreach (var old in hidden) { nodes.Remove(old.Id); ignoredSiteOre.Add(old.Ore); }
            string problem;
            try { problem = ValidateSite(ref point, width, settings.AvoidNaturalResources); }
            finally { foreach (var old in hidden) { nodes[old.Id] = old; ignoredSiteOre.Remove(old.Ore); } }
            if (problem != null) return problem;
            float radius = Rules.Radius(width);
            foreach (var corridor in roads)
                if (SegmentDistance(point, corridor.A, corridor.B) < radius + settings.RoadGap) return "Road/rail corridor.";
            foreach (var zone in zones) if (Gap(point, zone, radius + 10f) < 0f) return "Existing activity zone.";
            foreach (var plan in eventState.Points.Where(p => p.State != "Cancelled" && p.Landing != Vector3.zero))
                if (!ReferenceEquals(plan, selected) && SegmentDistance(point, plan.Landing, plan.Landing) < radius + Rules.Radius(plan.Width) + settings.NodeGap)
                    return "Overlapping planned meteor.";
            return null;
        }
        private string PickMineral()
        {
            int total = settings.MineralWeights.Values.Sum(), roll = UnityEngine.Random.Range(0, total);
            foreach (var pair in settings.MineralWeights)
            { if (roll < pair.Value) return pair.Key; roll -= pair.Value; }
            throw new Exception("Mineral weight selection failed.");
        }
        private bool FixedPointsMatch() => settings.FixedPointSeed.HasValue && settings.FixedPointSize.HasValue && settings.FixedPointWipe == SaveRestore.WipeId &&
            settings.FixedPointSeed.Value == unchecked((int)World.Seed) && settings.FixedPointSize.Value == World.Size;
        private void BeginWave(bool preview, bool immediate)
        {
            if (eventState.Phase == "Planning" || eventState.Phase == "Announced" || eventState.Phase == "Falling") throw new Exception("A wave is already preparing/falling.");
            if (!eventStorageReady || !preview && (!settings.Depletion || !settings.Rewards || !auditReady)) throw new Exception("Paid settlement/storage is not ready.");
            if (preview && nodes.Count > 0) throw new Exception("Clear/finish existing ore before a visual preview.");
            RefreshScene();
            eventState.Wave = Guid.NewGuid().ToString("N"); eventState.Preview = preview; eventState.Points.Clear();
            eventState.DueUtc = immediate ? Now : Now + settings.WarningSeconds;
            int count = settings.Points.Count > 0 ? settings.Points.Count : UnityEngine.Random.Range(settings.MinimumMeteors, settings.MaximumMeteors + 1);
            var minerals = new List<string> { "stone", "metal", "sulfur", "hqm" };
            while (minerals.Count < count) minerals.Add(PickMineral());
            for (int i = minerals.Count - 1; i > 0; i--) { int j = UnityEngine.Random.Range(0, i + 1); var item = minerals[i]; minerals[i] = minerals[j]; minerals[j] = item; }
            for (int i = 0; i < count; i++)
            {
                var custom = settings.Points.Count > 0 ? settings.Points[i] : null;
                var plan = new PointPlan { Mineral = custom?.Mineral ?? minerals[i], Width = custom?.Width ?? (i == 0 ? 30 : i <= 2 ? 20 : 10), ContainsCrate = custom != null ? custom.ContainsCrate : i <= 2 };
                if (custom?.X != null && FixedPointsMatch()) { plan.Landing = new Vector3(custom.X.Value, 0, custom.Z.Value); plan.Fixed = true; }
                eventState.Points.Add(plan);
            }
            // Hardest footprint first; fixed coordinates retain their matching plan.
            eventState.Points = eventState.Points.OrderByDescending(p => p.Width).ToList();
            planningIndex = searchAttempts = 0; rejectedSites.Clear();
            planningGrid = new SiteGrid(siteEntities); planningQuota = 0; planningScheduled = false; planningFrame = int.MinValue;
            planningMaxSliceMs = 0d; planningSlices = 0; eventState.Phase = "Planning";
            if (!SaveEventState()) throw new Exception("Wave schedule could not be persisted.");
            if (!preview) Broadcast(immediate ? "IncomingNow" : "IncomingWarning", Math.Ceiling(settings.WarningSeconds / 60f));
        }
        private void TickEvent()
        {
            if (!ready || unloading || !eventStorageReady) return;
            try
            {
                var live = new HashSet<ulong>(crates.Keys.Where(c => c != null && !c.IsDestroyed && c.net != null).Select(c => c.net.ID.Value));
                if (eventState.Crates.RemoveAll(c => c.Expires <= Now || !live.Contains(c.Net)) > 0) SaveEventState();
                if (eventState.OwedCrates.Count > 1000) eventState.OwedCrates.RemoveAll(d => d.State == "Done");
                foreach (var debt in eventState.OwedCrates.Where(d => d.State == "Pending" && d.RetryUtc <= Now).Take(1).ToArray()) FulfillCrate(debt);
                if (eventState.Phase == "Planning") { planningQuota = settings.CandidatesPerTick; PlanTick(); }
                if (eventState.Phase == "Announced" && Now >= eventState.DueUtc) StartLaunches();
                if (eventState.Phase == "Falling")
                {
                    foreach (var plan in eventState.Points.Where(p => p.State == "Planned" && p.LaunchUtc <= Now).ToArray()) Launch(plan);
                    if (eventState.Points.All(p => p.State == "Landed" || p.State == "Cancelled"))
                    { eventState.Phase = "Active"; eventState.NextUtc = Now + RandomInterval(); SaveEventState(); }
                }
                if (settings.Automatic && (eventState.Phase == "Idle" || eventState.Phase == "Active") && Now >= eventState.NextUtc - settings.WarningSeconds)
                    BeginWave(false, false);
            }
            catch (Exception ex) { PrintError("Event state stopped: " + ex.Message); CancelWave(false); settings.Automatic = false; SaveConfig(); }
        }
        private void PlanTick()
        {
            if (!ready || unloading || !eventStorageReady || eventState.Phase != "Planning") return;
            if (planningFrame == Time.frameCount) { SchedulePlanning(); return; }
            planningFrame = Time.frameCount; planningClock.Restart(); planningSlices++;
            try
            {
                int indexed = 0;
                while (planningGrid != null && !planningGrid.Complete && indexed < 128 && (indexed == 0 || planningClock.Elapsed.TotalMilliseconds < 2d))
                { planningGrid.BuildOne(); indexed++; }
                if (planningGrid != null && !planningGrid.Complete) return;
                for (int attempt = 0; planningQuota > 0 && planningIndex < eventState.Points.Count && (attempt == 0 && indexed == 0 || planningClock.Elapsed.TotalMilliseconds < 2d); attempt++)
                {
                    planningQuota--;
                    var plan = eventState.Points[planningIndex];
                    Vector3 point;
                    bool fixedPoint = plan.Fixed;
                    if (fixedPoint) point = plan.Landing;
                    else
                    {
                        Vector3 min = TerrainMeta.Position, max = TerrainMeta.Max;
                        point = new Vector3(UnityEngine.Random.Range(min.x + 40f, max.x - 40f), 0, UnityEngine.Random.Range(min.z + 40f, max.z - 40f));
                    }
                    searchAttempts++;
                    string problem;
                    selectingPlannedSite = true;
                    try { problem = ValidateEventSite(ref point, plan.Width, true, plan); }
                    finally { selectingPlannedSite = false; }
                    if (problem == null) { plan.Landing = point; planningIndex++; }
                    else
                    {
                        rejectedSites[problem] = rejectedSites.TryGetValue(problem, out int rejected) ? rejected + 1 : 1;
                        if (!fixedPoint && searchAttempts < settings.SearchAttempts) continue;
                        PostponeWave("Safe site search failed: " + problem); return;
                    }
                }
                if (planningIndex >= eventState.Points.Count)
                { eventState.Phase = "Announced"; SaveEventState(); planningGrid = null; }
            }
            finally
            {
                planningMaxSliceMs = Math.Max(planningMaxSliceMs, planningClock.Elapsed.TotalMilliseconds);
                if (eventState.Phase != "Planning")
                    Puts("Meteor planning: attempts=" + searchAttempts + "; slices=" + planningSlices + "; maxSliceMs=" + planningMaxSliceMs.ToString("F2", CultureInfo.InvariantCulture));
                else SchedulePlanning();
            }
        }
        private void SchedulePlanning()
        {
            if (planningScheduled || unloading || !ready || eventState.Phase != "Planning" || planningQuota <= 0 && (planningGrid == null || planningGrid.Complete)) return;
            planningScheduled = true;
            string wave = eventState.Wave;
            timer.Once(.02f, () =>
            {
                if (wave != eventState.Wave || unloading || !ready || eventState.Phase != "Planning") return;
                planningScheduled = false;
                try { PlanTick(); }
                catch (Exception ex)
                { PrintError("Planning stopped: " + ex.Message); CancelWave(false); settings.Automatic = false; SaveConfig(); }
            });
        }
        private void PostponeWave(string reason)
        {
            PrintWarning("Wave postponed: " + reason + "; attempts=" + searchAttempts + "; no clearance was relaxed.");
            if (!eventState.Preview) Broadcast("Postponed");
            eventState.Phase = "Idle"; eventState.Points.Clear(); eventState.NextUtc = Now + settings.RetryMinutes * 60d + settings.WarningSeconds;
            siteEntities = null; planningGrid = null; planningQuota = 0; SaveEventState();
        }
        private void StartLaunches()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            safetyBounds = new Dictionary<BaseEntity, Bounds>(); launchSafetyBoundsReads = 0;
            try
            {
                RefreshScene();
                foreach (var plan in eventState.Points)
                {
                    var point = plan.Landing;
                    if (ValidateEventSite(ref point, plan.Width, true, plan) != null) { PostponeWave("A planned site became unsafe."); return; }
                    plan.Landing = point;
                }
                // Only now retire the previous ore. Its earned crates retain independent deadlines.
                // Retirement happens after every site/path has passed, immediately before the first launch.
                float heading = UnityEngine.Random.Range(0f, 360f) * (float)Math.PI / 180f;
                Vector3 direction = new Vector3((float)Math.Sin(heading), 0, (float)Math.Cos(heading));
                for (int i = 0; i < eventState.Points.Count; i++)
                {
                    var plan = eventState.Points[i]; plan.Start = plan.Landing + Vector3.up * settings.FlightHeight - direction * settings.FlightTravel;
                    plan.LaunchUtc = Now + i * settings.LaunchSpacingSeconds;
                    if (!FlightClear(plan)) { PostponeWave("Diagonal flight path became unsafe."); return; }
                }
            }
            finally
            {
                // Cleanup/native spawn callbacks may mutate geometry. They must never observe this memo.
                safetyBounds = null;
                maximumLaunchSafetyMs = Math.Max(maximumLaunchSafetyMs, clock.Elapsed.TotalMilliseconds);
            }
            foreach (var node in nodes.Values.Where(n => n.Wave != eventState.Wave).ToArray()) RemoveNode(node);
            eventState.Phase = "Falling"; SaveEventState(); siteEntities = null;
        }
        private static Vector3 FlightPoint(PointPlan plan, float t)
            => new Vector3(plan.Start.x + (plan.Landing.x - plan.Start.x) * t,
                plan.Start.y + (plan.Landing.y - plan.Start.y) * t * t,
                plan.Start.z + (plan.Landing.z - plan.Start.z) * t);
        private bool FlightClear(PointPlan plan)
        {
            float radius = Rules.Radius(plan.Width);
            var samples = new Vector3[25]; var rays = new Ray[24]; var lengths = new float[24];
            Vector3 min = FlightPoint(plan, 0f), max = min;
            samples[0] = min;
            for (int i = 1; i <= 24; i++)
            {
                Vector3 point = samples[i] = FlightPoint(plan, i / 24f), direction = point - samples[i - 1];
                min = new Vector3(Math.Min(min.x, point.x), Math.Min(min.y, point.y), Math.Min(min.z, point.z));
                max = new Vector3(Math.Max(max.x, point.x), Math.Max(max.y, point.y), Math.Max(max.z, point.z));
                rays[i - 1] = new Ray(samples[i - 1], direction.normalized); lengths[i - 1] = direction.magnitude;
            }
            // Normalizing a float ray can round a hit distance back onto the segment endpoint.
            // Inflate only the broad-phase envelope; original exact native tests still decide every candidate.
            float coordinate = Math.Max(Math.Max(Math.Abs(min.x), Math.Abs(max.x)),
                Math.Max(Math.Max(Math.Abs(min.y), Math.Abs(max.y)), Math.Max(Math.Abs(min.z), Math.Abs(max.z))));
            float margin = Math.Max(0.01f, coordinate * 0.000001f);
            min = new Vector3(min.x - margin, min.y - margin, min.z - margin);
            max = new Vector3(max.x + margin, max.y + margin, max.z + margin);
            var entities = siteEntities ?? BaseNetworkable.serverEntities.OfType<BaseEntity>();
            foreach (var entity in entities)
            {
                if (entity == null || entity.IsDestroyed || entity is BasePlayer) continue;
                if (!(entity is BuildingBlock) && entity.OwnerID == 0) continue;
                var bounds = CurrentSiteBounds(entity); bounds.Expand(radius * 2f + 4f);
                // Broad phase uses the actual sampled segments and inclusive bounds; exact native ray tests remain authoritative.
                Vector3 low = bounds.min, high = bounds.max;
                if (high.x < min.x || low.x > max.x || high.y < min.y || low.y > max.y || high.z < min.z || low.z > max.z) continue;
                for (int i = 0; i < 24; i++)
                    if (bounds.Contains(samples[i]) || bounds.IntersectRay(rays[i], out float distance) && distance <= lengths[i]) return false;
            }
            return true;
        }
        private Node CreateEventOre(PointPlan plan)
        {
            var created = GameManager.server.CreateEntity(Prefab(plan.Mineral), plan.Start, Quaternion.identity);
            var ore = created as OreResourceEntity;
            if (ore == null) { if (created != null && !created.IsDestroyed) created.Kill(); throw new Exception("Meteor prefab unavailable."); }
            var node = new Node { Id = ++serial, Mineral = plan.Mineral, Width = plan.Width, Ore = ore, Wave = eventState.Wave, Plan = plan,
                Falling = true, Preview = eventState.Preview, PowderTotal = eventState.Preview ? 0 : PowderBudget(plan.Mineral, plan.Width), ExpireAt = float.PositiveInfinity,
                C4Count = settings.C4Counts[Tier(plan.Width)], Stock = new Stock(settings.ResourceBudgets[plan.Mineral][Tier(plan.Width)]), ContainsCrate = plan.ContainsCrate };
            IndexNode(node);
            try
            {
                ore.enableSaving = false; ore.globalBroadcast = true; ore.syncPosition = true; ore.useHotspotMinigame = false;
                var dispenser = ore.GetComponent<ResourceDispenser>();
                if (dispenser == null) throw new Exception("Missing native dispenser.");
                dispenser.containedItems = new List<ItemAmount>(); dispenser.finishBonus = new List<ItemAmount>();
                ore.Spawn();
                if (ore.IsDestroyed || ore.net == null) throw new Exception("Meteor spawn failed.");
                SetScale(ore, Rules.Scale(plan.Width));
                return node;
            }
            catch { RemoveNode(node); throw; }
        }
        private void Launch(PointPlan plan)
        {
            if (nodes.Count >= settings.MaxActiveNodes) { plan.State = "Cancelled"; SaveEventState(); return; }
            var point = plan.Landing;
            // Recheck immediately before each actual launch, with live rather than cached protection entities.
            var snapshot = siteEntities; siteEntities = null;
            try { if (ValidateEventSite(ref point, plan.Width, false, plan) != null || !FlightClear(plan)) { plan.State = "Cancelled"; SaveEventState(); return; } }
            finally { siteEntities = snapshot; }
            var node = CreateEventOre(plan); plan.State = "Flying";
            var colliders = node.Ore.GetComponentsInChildren<Collider>().Where(c => c != null && c.enabled).ToArray();
            foreach (var collider in colliders) collider.enabled = false;
            double started = Now; int steps = 0;
            timer.Repeat(.1f, (int)Math.Ceiling(settings.FlightSeconds * 10f) + 3, () =>
            {
                if (unloading || node.Ore == null || node.Ore.IsDestroyed || !nodes.ContainsKey(node.Id)) { plan.State = "Cancelled"; return; }
                if (!node.Falling) return;
                try
                {
                    float t = Math.Min(1f, (float)((Now - started) / settings.FlightSeconds));
                    // Linear horizontal travel and accelerating vertical fall; entire rock retains its final scale.
                    node.Ore.transform.position = FlightPoint(plan, t);
                    node.Ore.UpdateNetworkGroup(); node.Ore.SendNetworkUpdateImmediate(); steps++;
                    if (t >= 1f || steps >= Math.Ceiling(settings.FlightSeconds * 10f) + 2)
                    {
                        var landing = plan.Landing;
                        if (ValidateLanding(ref landing, plan.Width, node) != null) { RemoveNode(node); plan.State = "Cancelled"; SaveEventState(); return; }
                        node.Ore.transform.position = landing;
                        foreach (var collider in colliders) if (collider != null) collider.enabled = true;
                        node.Falling = false; Physics.SyncTransforms(); node.Ore.SendNetworkUpdateImmediate(); plan.State = "Landed";
                        RefreshMapMarkers(node); // Map presentation failure never cancels a landed ore or its budget.
                        if (node.Preview) node.ExpireAt = Time.realtimeSinceStartup + settings.LifetimeMinutes * 60f;
                        try { Effect.server.Run(ImpactEffect, landing + Vector3.up, Vector3.up); } catch (Exception ex) { PrintWarning("Impact presentation failed: " + ex.Message); }
                        SaveEventState();
                    }
                }
                catch (Exception ex) { RemoveNode(node); plan.State = "Cancelled"; PrintError("Flight cancelled: " + ex.Message); SaveEventState(); }
            });
            SaveEventState();
        }
        private string ValidateLanding(ref Vector3 point, float width, Node own)
        {
            nodes.Remove(own.Id); var scene = siteEntities;
            try { siteEntities = BaseNetworkable.serverEntities.OfType<BaseEntity>().Where(e => !ReferenceEquals(e, own.Ore)).ToArray(); return ValidateEventSite(ref point, width, false, own.Plan); }
            finally { siteEntities = scene; nodes[own.Id] = own; }
        }
        private void CancelWave(bool clearOre)
        {
            planningGrid = null; planningQuota = 0;
            foreach (var node in nodes.Values.Where(n => n.Falling || clearOre).ToArray()) RemoveNode(node);
            eventState.Phase = "Idle"; eventState.Points.Clear(); eventState.NextUtc = Now + RandomInterval(); siteEntities = null; planningGrid = null; planningQuota = 0; SaveEventState();
        }
        private bool Admin(ConsoleSystem.Arg arg)
        {
            if (arg.Player() == null || arg.Player().IsAdmin) return true;
            Reply(arg, "AdminOnly"); return false;
        }
        [ConsoleCommand("meteor.status")]
        private void EventStatus(ConsoleSystem.Arg arg)
        {
            if (!Admin(arg)) return;
            arg.ReplyWith("ready=" + ready + "; auditReady=" + auditReady + "; storageReady=" + eventStorageReady + "; automatic=" + settings.Automatic + "; rewards=" + settings.Rewards + "; phase=" + eventState.Phase +
                "; planned=" + eventState.Points.Count + "; nodes=" + nodes.Count + "; markers=" + nodes.Values.Sum(n => (n.NameMarker != null && !n.NameMarker.IsDestroyed ? 1 : 0) + (n.RadiusMarker != null && !n.RadiusMarker.IsDestroyed ? 1 : 0)) + "; crates=" + crates.Count + "; attempts=" + searchAttempts +
                "; chosen=" + eventState.Points.Count(p => p.Landing != Vector3.zero) + "; pendingRefunds=" + audit.Tickets.Count(t => t.State == "RefundDue") + "; powderEnabled=" + settings.MedicinePowder.Enabled + "; powderReady=" + (PowderStackLimit() > 0) + "; pendingPowder=" + audit.Receipts.Count(r => r.PowderState == "Pending") + "; unresolved=" + audit.Receipts.Count(r => !ReceiptCertain(r)) +
                "; launchSafetyBoundsReads=" + launchSafetyBoundsReads + "; maximumLaunchSafetyMs=" + maximumLaunchSafetyMs.ToString("F2", CultureInfo.InvariantCulture) +
                "; nextUtc=" + DateTimeOffset.FromUnixTimeSeconds((long)eventState.NextUtc).UtcDateTime.ToString("u") +
                (arg.Args != null && arg.Args.Length == 1 && arg.Args[0] == "details" ? "\nrejected=" + string.Join(" | ", rejectedSites.Select(pair => pair.Key + "=" + pair.Value)) + "\n" + string.Join("\n", nodes.Values.Select(Report)) + "\n" + string.Join("\n", crates.Keys.Where(c => c != null && !c.IsDestroyed).Select(c => c.ShortPrefabName + "; public=" + (c.OwnerID == 0) + "; lootable=" + c.isLootable + "; stacks=" + (c.inventory?.itemList.Count ?? -1) + (c is HackableLockedCrate h ? "; unlocked=" + h.IsFullyHacked() : ""))) : ""));
        }
        [ConsoleCommand("meteor.start")]
        private void EventStart(ConsoleSystem.Arg arg)
        {
            if (!Admin(arg) || !ready) return;
            if (arg.Args != null && (arg.Args.Length > 1 || arg.Args.Length == 1 && arg.Args[0] != "now")) { Reply(arg, "StartUsage"); return; }
            try { BeginWave(false, arg.Args != null && arg.Args.Length == 1); Reply(arg, "WaveQueued"); }
            catch (Exception ex) { Reply(arg, "CommandFailed", Reason(arg.Player(), ex.Message)); }
        }
        [ConsoleCommand("meteor.preview")]
        private void EventPreview(ConsoleSystem.Arg arg)
        {
            if (!Admin(arg) || !ready) return;
            if (settings.Automatic) { Reply(arg, "AutoOffRequired"); return; }
            try { BeginWave(true, true); Reply(arg, "PreviewQueued"); }
            catch (Exception ex) { Reply(arg, "CommandFailed", Reason(arg.Player(), ex.Message)); }
        }
        [ConsoleCommand("meteor.stop")]
        private void EventStop(ConsoleSystem.Arg arg)
        { if (!Admin(arg) || !ready) return; settings.Automatic = false; CancelWave(true); SaveConfig(); Reply(arg, "EventsStopped"); }
        [ConsoleCommand("meteor.auto")]
        private void EventAuto(ConsoleSystem.Arg arg)
        {
            if (!Admin(arg) || !ready) return;
            if (arg.Args == null || arg.Args.Length != 1 || (arg.Args[0] != "on" && arg.Args[0] != "off")) { Reply(arg, "AutoUsage"); return; }
            bool enabled = arg.Args[0] == "on";
            if (enabled && (!settings.Rewards || !settings.Depletion || !auditReady || !eventStorageReady)) { Reply(arg, "SettlementUnavailable"); return; }
            settings.Automatic = enabled; SaveConfig(); SaveEventState(); Reply(arg, "AutoSet", enabled);
        }
        [ConsoleCommand("meteor.audit")]
        private void EventAudit(ConsoleSystem.Arg arg)
        {
            if (!Admin(arg)) return;
            if (arg.Args != null && arg.Args.Length == 3 && arg.Args[0] == "retrycrate" && arg.Args[2] == "unissued")
            {
                var debt = eventState.OwedCrates.FirstOrDefault(d => d.Id == arg.Args[1] && d.State == "Review");
                if (debt == null || eventState.Crates.Any(c => c.Debt == debt.Id)) { Reply(arg, "CrateRetryRejected"); return; }
                debt.State = "Pending"; debt.RetryUtc = Now; SaveEventState();
                Reply(arg, "CrateRetryQueued"); return;
            }
            if (arg.Args != null && arg.Args.Length == 2 && arg.Args[0] == "acknowledge")
            {
                var receipt = audit.Receipts.FirstOrDefault(r => r.Id == arg.Args[1] && !ReceiptCertain(r));
                if (receipt == null) { Reply(arg, "UnknownReceipt"); return; }
                // Operator has reviewed native inventory/world evidence; acknowledgement never replays payment.
                receipt.State = "Committed";
                if (receipt.PowderBudget > 0) receipt.PowderState = "Committed"; // reviewed, never silently reissue medicine
                var ticket = FindTicket(receipt.Ticket); if (ticket != null) ticket.State = "Reviewed";
                auditReady = audit.Receipts.All(ReceiptCertain) && audit.Tickets.All(t => t.State != "Uncertain");
                SaveAudit(receipt, ticket); Reply(arg, "ReviewRecorded"); return;
            }
            arg.ReplyWith("Receipts=" + audit.Receipts.Count + "; pendingRefunds=" + audit.Tickets.Count(t => t.State == "RefundDue") +
                "\n" + string.Join("\n", audit.Receipts.Where(r => !ReceiptResolved(r)).Select(r => r.Id + ": " + r.Item + " " + r.Delivered + "/" + r.Requested + " " + r.State + "; powder=" + r.PowderDelivered + "/" + r.PowderRequested + " " + r.PowderState)) +
                "\n" + string.Join("\n", audit.Tickets.Where(t => t.State == "Uncertain").Select(t => "Ticket review: " + t.Id + " " + t.State)) +
                "\n" + string.Join("\n", eventState.OwedCrates.Where(d => d.State == "Review").Select(d => "Crate review: " + d.Id)));
        }
        private void FulfillCrate(CrateDebt debt)
        {
            if (!settings.Rewards || !auditReady || debt.State != "Pending") return;
            debt.Attempts++; debt.RetryUtc = Now + 30d;
            if (!LootReady()) { SaveEventState(); return; }
            debt.State = "Creating"; if (!SaveEventState()) return;
            int before = crates.Count;
            currentCrateDebt = debt.Id;
            try { CreateRewardCrate(debt.Position, debt.Hackable); }
            finally { currentCrateDebt = null; }
            debt.State = crates.Count > before ? "Done" : "Review"; SaveEventState();
        }
        private sealed class VectorJson : JsonConverter
        {
            public override bool CanConvert(Type type) => type == typeof(Vector3);
            public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
            {
                var v = (Vector3)value; writer.WriteStartObject();
                writer.WritePropertyName("x"); writer.WriteValue(v.x); writer.WritePropertyName("y"); writer.WriteValue(v.y); writer.WritePropertyName("z"); writer.WriteValue(v.z); writer.WriteEndObject();
            }
            public override object ReadJson(JsonReader reader, Type type, object existing, JsonSerializer serializer)
            {
                var obj = Newtonsoft.Json.Linq.JObject.Load(reader);
                var v = new Vector3((float)obj["x"], (float)obj["y"], (float)obj["z"]);
                if (!Rules.Finite(v.x) || !Rules.Finite(v.y) || !Rules.Finite(v.z)) throw new JsonSerializationException("Invalid persisted vector.");
                return v;
            }
        }
        private static readonly JsonSerializerSettings SnapshotJson = new JsonSerializerSettings { Converters = new List<JsonConverter> { new VectorJson() } };
        private T ReadSnapshot<T>(string relative)
        {
            string path = Path.Combine(Interface.Oxide.DataDirectory, relative + ".json");
            return File.Exists(path) ? JsonConvert.DeserializeObject<T>(File.ReadAllText(path), SnapshotJson) : default(T);
        }
        private void AtomicWrite(string relative, object value)
        {
            string path = Path.Combine(Interface.Oxide.DataDirectory, relative + ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + ".tmp";
            byte[] bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(value, Formatting.Indented, SnapshotJson));
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
            if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
        }
        private void OnLootEntity(BasePlayer player, BaseEntity entity)
        { if (entity is LootContainer crate) MarkCrateOpened(crate); }
        private void OnItemRemovedFromContainer(ItemContainer container, Item item)
        { if (container?.entityOwner is LootContainer crate) MarkCrateOpened(crate); }
        private void MarkCrateOpened(LootContainer crate)
        {
            if (crate == null || !crates.ContainsKey(crate) || crate.net == null) return;
            var record = eventState.Crates.FirstOrDefault(c => c.Net == crate.net.ID.Value);
            if (record == null || record.Opened) return;
            record.Opened = true; SaveEventState();
        }
        private void UpdateTicketPositions()
        {
            if (!settings.Rewards || !auditReady) return;
            foreach (var charge in charges.Values.Where(c => !c.Consumed && c.OwnerBound && !string.IsNullOrEmpty(c.Ticket)))
            {
                var ticket = FindTicket(charge.Ticket);
                if (ticket == null || ticket.State != "Reserved") continue;
                var position = DeliveryPosition(ActorFor(charge));
                if (ticket.Position != position) { ticket.Position = position; if (!SaveAudit(null, ticket)) return; }
            }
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
    }
}
