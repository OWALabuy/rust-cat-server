// PlantLink evolves Plant Aura for this server. Planting socket construction follows MIT-licensed
// Farm Tools 1.2.3 by Clearshot; see PlantLink.NOTICE.md.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("PlantLink", "OWALabuy", "1.0.0")]
    [Description("Manual farm-floor linking and nearby planting assistance for PVE farms.")]
    public class PlantLink : RustPlugin
    {
        private const string LinkPatchId = "kitty.plantlink.floor";

        private static readonly MethodInfo TakeClonesMethod =
            typeof(GrowableEntity).GetMethod("TakeClones", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo HarvestCounter =
            AccessTools.Field(typeof(GrowableEntity), "harvests");

        private static readonly string[] SummaryCountKeys =
        {
            "SummaryHarvest", "SummaryClone", "SummaryClear", "SummaryPlant", "SummarySkipped", "SummaryRemaining"
        };

        private static PlantLink linkInstance;
        private static Delivery activeDelivery;
        private static PlantScope activePlantScope;

        #region Config

        private sealed class Settings
        {
            [JsonProperty("Nearby default radius (meters)")]
            public float DefaultRadius = 4f;

            [JsonProperty("Nearby minimum radius (meters)")]
            public float MinimumRadius = 1f;

            [JsonProperty("Nearby maximum radius (meters)")]
            public float MaximumRadius = 4f;

            [JsonProperty("Idle auto-close timeout (seconds)")]
            public float IdleSeconds = 30f;

            [JsonProperty("Nearby scan interval (seconds)")]
            public float ScanSeconds = 0.5f;

            [JsonProperty("Nearby operations per scan")]
            public int OperationsPerScan = 4;

            [JsonProperty("Nearby minimum free main inventory slots to collect")]
            public int FreeMainSlotsForCollect = 4;

            [JsonProperty("Nearby inventory-full notice cooldown (seconds)")]
            public float FullNoticeCooldownSeconds = 8f;

            [JsonProperty("Nearby planter search extra margin (meters)")]
            public float SearchMargin = 2f;

            [JsonProperty("Floor height tolerance (meters)")]
            public float FloorTolerance = 0.35f;

            [JsonProperty("Floor support raycast upward offset (meters)")]
            public float SupportProbeUp = 0.15f;

            [JsonProperty("Floor support raycast length (meters)")]
            public float SupportProbeLength = 2f;

            [JsonProperty("Floor adjacent planter max gap (meters)")]
            public float NeighborGap = 0.30f;

            [JsonProperty("Floor max linked planters")]
            public int MaxLinkedPlanters = 512;

            [JsonProperty("Floor attempts per player per window")]
            public int AttemptsPerWindow = 8;

            [JsonProperty("Floor global attempts per window")]
            public int GlobalAttemptsPerWindow = 64;

            [JsonProperty("Floor execution window (seconds)")]
            public float WindowSeconds = 0.1f;

            [JsonProperty("Floor max batch duration (seconds)")]
            public float BatchTimeoutSeconds = 180f;

            [JsonProperty("Floor manual trigger reach (meters)")]
            public float TriggerReach = 4f;

            [JsonProperty("Floor planter position drift tolerance (meters)")]
            public float PlanterMoveTolerance = 0.05f;

            [JsonProperty("Floor planter rotation drift tolerance (degrees)")]
            public float PlanterRotationTolerance = 1f;

            [JsonProperty("Floor overflow drop height offset (meters)")]
            public float DropHeightOffset = 0.25f;
        }

        private Settings settings;

        protected override void LoadDefaultConfig()
        {
            settings = new Settings();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                settings = Config.ReadObject<Settings>() ?? new Settings();
                SanitizeConfig();
            }
            catch (Exception ex)
            {
                PrintWarning("Invalid PlantLink config; using defaults: " + ex.Message);
                settings = new Settings();
                SanitizeConfig();
            }
        }

        protected override void SaveConfig() => Config.WriteObject(settings, true);

        private void SanitizeConfig()
        {
            settings.MinimumRadius = Mathf.Clamp(settings.MinimumRadius, 0.5f, 10f);
            settings.MaximumRadius = Mathf.Clamp(settings.MaximumRadius, settings.MinimumRadius, 12f);
            settings.DefaultRadius = Mathf.Clamp(settings.DefaultRadius, settings.MinimumRadius, settings.MaximumRadius);
            settings.IdleSeconds = Mathf.Clamp(settings.IdleSeconds, 5f, 600f);
            settings.ScanSeconds = Mathf.Clamp(settings.ScanSeconds, 0.2f, 5f);
            settings.OperationsPerScan = Mathf.Clamp(settings.OperationsPerScan, 1, 32);
            settings.FreeMainSlotsForCollect = Mathf.Clamp(settings.FreeMainSlotsForCollect, 0, 24);
            settings.FullNoticeCooldownSeconds = Mathf.Clamp(settings.FullNoticeCooldownSeconds, 1f, 60f);
            settings.SearchMargin = Mathf.Clamp(settings.SearchMargin, 0.5f, 8f);
            settings.FloorTolerance = Mathf.Clamp(settings.FloorTolerance, 0.05f, 2f);
            settings.SupportProbeUp = Mathf.Clamp(settings.SupportProbeUp, 0.05f, 1f);
            settings.SupportProbeLength = Mathf.Clamp(settings.SupportProbeLength, 0.5f, 5f);
            settings.NeighborGap = Mathf.Clamp(settings.NeighborGap, 0.05f, 2f);
            settings.MaxLinkedPlanters = Mathf.Clamp(settings.MaxLinkedPlanters, 1, 2048);
            settings.AttemptsPerWindow = Mathf.Clamp(settings.AttemptsPerWindow, 1, 64);
            settings.GlobalAttemptsPerWindow = Mathf.Clamp(settings.GlobalAttemptsPerWindow, settings.AttemptsPerWindow, 256);
            settings.WindowSeconds = Mathf.Clamp(settings.WindowSeconds, 0.05f, 1f);
            settings.BatchTimeoutSeconds = Mathf.Clamp(settings.BatchTimeoutSeconds, 15f, 600f);
            settings.TriggerReach = Mathf.Clamp(settings.TriggerReach, 1f, 8f);
            settings.PlanterMoveTolerance = Mathf.Clamp(settings.PlanterMoveTolerance, 0.01f, 0.5f);
            settings.PlanterRotationTolerance = Mathf.Clamp(settings.PlanterRotationTolerance, 0.1f, 15f);
            settings.DropHeightOffset = Mathf.Clamp(settings.DropHeightOffset, 0.05f, 1.5f);
        }

        #endregion

        #region Models & State

        private enum CollectMode { None, Harvest, Clone }

        [Flags]
        private enum LinkAction { Harvest = 1, Clone = 2, Plant = 4, Clear = 8 }

        private sealed class Session
        {
            public BasePlayer Player;
            public CollectMode Collect;
            public bool Plant;
            public float Radius;
            public float LastActivity;
            public float LastFullNotice;
            public string LastSeedKey;
            public int PreferredBeltSlot;
            public bool Building;
            public float LastBuildAttempt;
        }

        private sealed class FloorMode
        {
            public BasePlayer Player;
            public LinkAction Actions;
            public float LastActivity;
        }

        private sealed class Delivery
        {
            public BasePlayer Player;
            public int Dropped;
            public bool Failed;
            public readonly HashSet<Item> NativeItems = new HashSet<Item>();
        }

        private sealed class FailedDrop
        {
            public Item Item;
            public BasePlayer Player;
            public Vector3 Position;
        }

        private sealed class Trigger
        {
            public FloorMode Mode;
            public BasePlayer Player;
            public PlanterBox Root;
            public GrowableEntity Crop;
            public LinkAction Action;
            public string Key;
            public int Harvests;
            public int InventoryBefore;
            public Item Seed;
            public Item SelectedAfter;
            public int SeedAmount;
            public int BeltSlot;
            public Delivery Output;
            public Delivery PreviousOutput;
            public BuildingPrivlidge RootCupboard;
        }

        private sealed class Geometry
        {
            public PlanterBox Planter;
            public uint Building;
            public float Height;
            public Vector2[] Polygon;
            public Vector3 Position;
            public Quaternion Rotation;
        }

        private struct FloorRange
        {
            public int MinX;
            public int MaxX;
            public int MinY;
            public int MaxY;
        }

        private sealed class Work
        {
            public PlanterBox Planter;
            public GrowableEntity Crop;
            public Socket_Base Socket;
            public LinkAction Action;
        }

        private sealed class Batch
        {
            public Trigger Trigger;
            public uint Building;
            public float Height;
            public float Started;
            public List<Geometry> DiscoveredArea;
            public readonly Dictionary<PlanterBox, Geometry> Area = new Dictionary<PlanterBox, Geometry>();
            public readonly List<Work> Work = new List<Work>();
            public int Cursor;
            public int Planters;
            public int Harvested;
            public int Cloned;
            public int Cleared;
            public int Planted;
            public int Skipped;
            public int Remaining;
            public int InBag;
            public int Dropped;
            public int BeltSlot;
            public bool NaturalExhaustion;
            public Item ExpectedAfterExhaustion;
            public string StopReason;
        }

        private sealed class PlantScope
        {
            public Batch Batch;
            public Planner Planner;
            public Construction Component;
            public Construction.Target Target;
            public bool DistanceAllowed;
        }

        private readonly Dictionary<ulong, Session> sessions = new Dictionary<ulong, Session>();
        private readonly Dictionary<ulong, FloorMode> floors = new Dictionary<ulong, FloorMode>();
        private readonly Dictionary<ulong, Trigger> pendingTriggers = new Dictionary<ulong, Trigger>();
        private readonly Dictionary<ulong, Batch> batches = new Dictionary<ulong, Batch>();
        private readonly List<FailedDrop> failedDrops = new List<FailedDrop>();
        private readonly HashSet<Item> failedDropItems = new HashSet<Item>();

        private readonly List<ulong> idBuffer = new List<ulong>();
        private readonly List<PlanterBox> planterBuffer = new List<PlanterBox>();
        private readonly List<GrowableEntity> cropBuffer = new List<GrowableEntity>();
        private readonly object[] singleArg = new object[1];

        private Harmony linkHarmony;
        private bool linkingReady;
        private int automaticDepth;

        private Timer auraTimer;
        private Timer floorTimer;

        #endregion

        #region Lifecycle & Lang

        private void Init()
        {
            if (TakeClonesMethod == null)
            {
                PrintError("GrowableEntity.TakeClones is unavailable; clone mode cannot run on this server build.");
            }

            InstallHarmonyPatches();
        }

        private void Unload()
        {
            linkingReady = false;

            auraTimer?.Destroy();
            auraTimer = null;
            floorTimer?.Destroy();
            floorTimer = null;

            idBuffer.Clear();
            foreach (ulong id in floors.Keys)
            {
                idBuffer.Add(id);
            }
            for (int i = 0; i < idBuffer.Count; i++)
            {
                DisableFloor(idBuffer[i], "Reload", true);
            }

            idBuffer.Clear();
            foreach (ulong id in sessions.Keys)
            {
                idBuffer.Add(id);
            }
            for (int i = 0; i < idBuffer.Count; i++)
            {
                CloseNearby(idBuffer[i], "Reload");
            }

            pendingTriggers.Clear();
            batches.Clear();

            // Never pin live Item/BasePlayer references in AppDomain; attempt one final fallback drop.
            for (int i = 0; i < failedDrops.Count; i++)
            {
                FailedDrop pending = failedDrops[i];
                if (pending.Item != null && !pending.Item.IsRemoved() && pending.Item.parent == null && pending.Item.amount > 0)
                {
                    Vector3 pos = pending.Player != null && pending.Player.IsConnected
                        ? pending.Player.transform.position + Vector3.up * settings.DropHeightOffset
                        : pending.Position;
                    pending.Item.Drop(pos, Vector3.zero);
                }
            }
            failedDrops.Clear();
            failedDropItems.Clear();

            linkHarmony?.UnpatchAll(LinkPatchId);
            linkHarmony = null;
            activeDelivery = null;
            activePlantScope = null;
            if (linkInstance == this)
            {
                linkInstance = null;
            }
        }

        private void InstallHarmonyPatches()
        {
            linkInstance = this;
            try
            {
                if (HarvestCounter == null || TakeClonesMethod == null)
                {
                    throw new MissingMethodException("Growable collection API");
                }

                linkHarmony = new Harmony(LinkPatchId);
                linkHarmony.UnpatchAll(LinkPatchId);

                Patch(AccessTools.Method(typeof(GrowableEntity), "PickFruit", new[] { typeof(BasePlayer), typeof(bool) }),
                    prefix: nameof(FruitPre), finalizer: nameof(CollectFinal));
                Patch(TakeClonesMethod,
                    prefix: nameof(ClonePre), finalizer: nameof(CollectFinal));
                Patch(AccessTools.Method(typeof(GrowableEntity), "RemoveDying", new[] { typeof(BasePlayer) }),
                    prefix: nameof(ClearPre), finalizer: nameof(CollectFinal));
                Patch(AccessTools.Method(typeof(Planner), "DoBuild", new[] { typeof(Construction.Target), typeof(Construction) }),
                    prefix: nameof(BuildPre), finalizer: nameof(BuildFinal));
                Patch(AccessTools.Method(typeof(Item), "Drop", new[] { typeof(Vector3), typeof(Vector3), typeof(Quaternion) }),
                    prefix: nameof(DropPre), finalizer: nameof(DropFinal));
                Patch(AccessTools.Method(typeof(BasePlayer), "GiveItem", new[] { typeof(Item), typeof(BaseEntity.GiveItemReason), typeof(GiveItemOptions) }),
                    prefix: nameof(GivePre));
                Patch(AccessTools.Method(typeof(Planner), "HasLineOfSight", new[] { typeof(BasePlayer), typeof(Vector3), typeof(Construction.Target), typeof(Construction) }),
                    prefix: nameof(PlannerLosPre));
                Patch(AccessTools.Method(typeof(Planner), "HasLineOfSight", new[] { typeof(Construction.Placement).MakeByRefType(), typeof(Construction), typeof(Construction.Target) }),
                    prefix: nameof(PlacementLosPre));
                Patch(AccessTools.Method(typeof(Construction), "UpdatePlacement", new[] { typeof(Transform), typeof(Construction), typeof(Construction.Target).MakeByRefType() }),
                    prefix: nameof(PlacementPre), finalizer: nameof(PlacementFinal), transpiler: nameof(PlacementDistancePatch));

                linkingReady = true;
            }
            catch (Exception ex)
            {
                PrintError("PlantLink floor mode unavailable: " + ex.Message);
                linkHarmony?.UnpatchAll(LinkPatchId);
                linkHarmony = null;
            }
        }

        private void Patch(MethodInfo method, string prefix = null, string finalizer = null, string transpiler = null)
        {
            if (method == null)
            {
                throw new MissingMethodException(prefix ?? transpiler);
            }

            linkHarmony.Patch(
                method,
                prefix == null ? null : new HarmonyMethod(typeof(PlantLink), prefix),
                null,
                transpiler == null ? null : new HarmonyMethod(typeof(PlantLink), transpiler),
                finalizer == null ? null : new HarmonyMethod(typeof(PlantLink), finalizer));
        }

        private void EnsureAuraTimer()
        {
            if (sessions.Count > 0 && auraTimer == null)
            {
                auraTimer = timer.Every(settings.ScanSeconds, ScanNearbySessions);
            }
            else if (sessions.Count == 0 && auraTimer != null)
            {
                auraTimer.Destroy();
                auraTimer = null;
            }
        }

        private void EnsureFloorTimer()
        {
            bool active = floors.Count > 0 || batches.Count > 0 || failedDrops.Count > 0;
            if (active && floorTimer == null)
            {
                floorTimer = timer.Every(settings.WindowSeconds, StepFloorWork);
            }
            else if (!active && floorTimer != null)
            {
                floorTimer.Destroy();
                floorTimer = null;
            }
        }

        protected override void LoadDefaultMessages()
        {
            var en = new Dictionary<string, string>
            {
                ["NearHelpV020"] = "<color=#71d97a>/paura — Farm Aura (1-4m)</color>\n" +
                    "/paura [h|c] [p] [1-4]  (h=harvest/clear, c=clone, p=replant)\n" +
                    "/paura status · /paura off  (auto-stops after 30s idle or tool switch)",
                ["Started"] = "Farm Aura on: {0} ({1}m).",
                ["Status"] = "Farm Aura: {0} ({1}m, {2}s idle left).",
                ["Off"] = "Farm Aura off ({0}).",
                ["Manual"] = "stopped",
                ["Idle"] = "30s idle",
                ["Tool"] = "switched tool",
                ["Death"] = "died",
                ["Reload"] = "reloaded",
                ["InvalidArgs"] = "Invalid command. Type /paura help for usage.",
                ["NeedSeed"] = "Hold a seed or clone to plant.",
                ["NeedEmptyOrSeed"] = "Hold a seed/clone, or use an empty hand to harvest.",
                ["CloneUnavailable"] = "Cloning unavailable right now.",
                ["Full"] = "Need at least 4 free inventory slots — skipped nearby crops.",
                ["Harvest"] = "harvest",
                ["Clone"] = "clone",
                ["Plant"] = "plant",
                ["LinkHelpV021"] = "<color=#71d97a>/plink — Floor-Wide Crop Link</color>\n" +
                    "/plink [h|c|p] — harvest, clone, or plant one crop; linked planters on the same floor auto-repeat for matching genes.\n" +
                    "/plink preview · /plink status · /plink off · /paura (nearby aura)\n" +
                    "Uses carried seeds; overflow drops at your feet. Auto-stops after 30s idle.",
                ["LinkOnV021"] = "PlantLink on ({0}). Tend one crop to trigger the floor (30s idle auto-off).",
                ["LinkStatusV021"] = "PlantLink: {0} | {1} | {2}s left.",
                ["BatchActive"] = "running",
                ["BatchNone"] = "ready",
                ["LinkOff"] = "PlantLink off ({0}).",
                ["LinkUnavailable"] = "Floor mode unavailable; /paura still works.",
                ["LinkRecovered"] = "Recovered output dropped at your feet: {0}.",
                ["LinkArgs"] = "Usage: /plink [h|c|p] | preview | status | off | help",
                ["SummaryHarvest"] = "harvested {0}",
                ["SummaryClone"] = "cloned {0}",
                ["SummaryClear"] = "cleared {0}",
                ["SummaryPlant"] = "planted {0}",
                ["SummarySkipped"] = "skipped {0}",
                ["SummaryRemaining"] = "{0} empty slots left",
                ["SummaryDropped"] = "{0} dropped",
                ["SummaryEmpty"] = "No eligible crops.",
                ["LinkPreview"] = "Connected: {0} planters, {1} empty slots.",
                ["FarmBusy"] = "Planters changed during scan. Try again.",
                ["LinkNoFarm"] = "Aim at a planter box you have access to on a floor or foundation.",
                ["LinkSummary"] = "PlantLink ({0} planters): harvested {1}, cloned {2}, cleared {3}, planted {4} | skipped {5}, empty {6} | inventory +{7}, dropped {8}. {9}",
                ["ModeSwitch"] = "mode switched",
                ["SeedChanged"] = "held item changed",
                ["NoSeeds"] = "out of matching seeds",
                ["BatchDone"] = "done",
                ["BatchInterrupted"] = "interrupted",
                ["AreaChanged"] = "access or floor changed",
                ["DeliveryFailed"] = "couldn't drop overflow — stopped",
                ["AreaTooLarge"] = "exceeds 512-planter limit",
                ["Creative"] = "exit creative free-build mode first"
            };

            var zh = new Dictionary<string, string>
            {
                ["NearHelpV020"] = "<color=#71d97a>/paura — 近身种植光环（1-4 米）</color>\n" +
                    "/paura [h|c] [p] [1-4]（h 收获清枯、c 克隆、p 补种）\n" +
                    "/paura status 查状态 · /paura off 关闭（30 秒闲置或切工具自动关）",
                ["Started"] = "种植光环已开：{0}（{1} 米）。",
                ["Status"] = "种植光环：{0}（{1} 米，{2} 秒后闲置关）。",
                ["Off"] = "种植光环已关（{0}）。",
                ["Manual"] = "手动关闭",
                ["Idle"] = "30 秒无操作",
                ["Tool"] = "切走工具",
                ["Death"] = "死亡",
                ["Reload"] = "重载",
                ["InvalidArgs"] = "参数不对，输 /paura help 看用法。",
                ["NeedSeed"] = "补种要先手里拿着种子或克隆体。",
                ["NeedEmptyOrSeed"] = "请拿种子/克隆体，或空手只收割。",
                ["CloneUnavailable"] = "取克隆暂不可用，稍后再试。",
                ["Full"] = "主背包至少留 4 个空位，已跳过附近作物。",
                ["Harvest"] = "收获",
                ["Clone"] = "克隆",
                ["Plant"] = "补种",
                ["LinkHelpV021"] = "<color=#71d97a>/plink — 整层种植联动</color>\n" +
                    "/plink [h|c|p]：正常收/克隆/种一株，整层连通种植箱同基因自动跟进。\n" +
                    "/plink preview 看连通数 · /plink status · /plink off · /paura 近身光环\n" +
                    "只耗随身种苗，满包掉脚下，30 秒无操作自动关。",
                ["LinkOnV021"] = "整层联动已开（{0}）：正常处理一株即可触发整层（30 秒闲置自动关）。",
                ["LinkStatusV021"] = "整层联动：{0}｜{1}｜剩余 {2} 秒。",
                ["BatchActive"] = "执行中",
                ["BatchNone"] = "待触发",
                ["LinkOff"] = "整层联动已关（{0}）。",
                ["LinkUnavailable"] = "整层联动暂不可用，先用 /paura。",
                ["LinkRecovered"] = "上次未发完的产物已掉在脚下：{0}。",
                ["LinkArgs"] = "用法：/plink [h c p] | preview | status | off | help",
                ["SummaryHarvest"] = "收 {0} 株",
                ["SummaryClone"] = "克隆 {0} 株",
                ["SummaryClear"] = "清枯 {0} 株",
                ["SummaryPlant"] = "种 {0} 株",
                ["SummarySkipped"] = "跳过 {0} 株",
                ["SummaryRemaining"] = "余 {0} 空位",
                ["SummaryDropped"] = "{0} 份掉脚下",
                ["SummaryEmpty"] = "没有符合条件的作物。",
                ["LinkPreview"] = "连通范围：{0} 个种植箱，{1} 个空位。",
                ["FarmBusy"] = "扫描时农田变动，再试一次。",
                ["LinkNoFarm"] = "准星请对准有权限、放在地板上的种植箱。",
                ["LinkSummary"] = "联动完成（{0} 箱）：收 {1}、克隆 {2}、清枯 {3}、种 {4}｜跳过 {5}、空位 {6}｜入包 +{7}、落地 {8}。{9}",
                ["ModeSwitch"] = "切换模式",
                ["SeedChanged"] = "换了手上的种苗或工具",
                ["NoSeeds"] = "随身种苗用光了",
                ["BatchDone"] = "完成",
                ["BatchInterrupted"] = "已中断",
                ["AreaChanged"] = "权限或楼层变动",
                ["DeliveryFailed"] = "产物落地失败，已停止",
                ["AreaTooLarge"] = "超出 512 箱上限",
                ["Creative"] = "请先退出免费建造模式"
            };

            var ru = new Dictionary<string, string>
            {
                ["NearHelpV020"] = "<color=#71d97a>/paura — автоферма рядом (1–4 м)</color>\n" +
                    "/paura [h|c] [p] [1-4]  (h — сбор урожая и уборка сухих растений, c — клоны, p — посадка)\n" +
                    "/paura status · /paura off  (отключается через 30 с простоя или при смене предмета)",
                ["Started"] = "Автоферма включена: {0} (радиус {1} м).",
                ["Status"] = "Автоферма: {0} (радиус {1} м, до отключения {2} с).",
                ["Off"] = "Автоферма отключена ({0}).",
                ["Manual"] = "вручную",
                ["Idle"] = "30 с бездействия",
                ["Tool"] = "смена предмета",
                ["Death"] = "смерть",
                ["Reload"] = "перезагрузка",
                ["InvalidArgs"] = "Неверные аргументы. Введите /paura help.",
                ["NeedSeed"] = "Для посадки возьмите в руки семена или клон.",
                ["NeedEmptyOrSeed"] = "Возьмите семена или клон. Для сбора оставьте руки пустыми.",
                ["CloneUnavailable"] = "Сейчас нельзя взять клоны. Попробуйте позже.",
                ["Full"] = "Сбор рядом приостановлен. Освободите 4 ячейки в основном инвентаре.",
                ["Harvest"] = "сбор",
                ["Clone"] = "клоны",
                ["Plant"] = "посадка",
                ["LinkHelpV021"] = "<color=#71d97a>/plink — грядки одного этажа</color>\n" +
                    "/plink [h c p] — соберите урожай (h), возьмите клон (c) или посадите растение (p). " +
                    "Действие повторится на связанных грядках этажа для растений с теми же генами.\n" +
                    "/plink preview — охват · /plink status — режим · /plink off — выключить · /paura — автоферма рядом\n" +
                    "Семена и клоны берутся из инвентаря. Излишки упадут под ноги. Отключение через 30 с простоя.",
                ["LinkOnV021"] = "Грядки этажа связаны ({0}). Начните с одного растения. Отключение через 30 с простоя.",
                ["LinkStatusV021"] = "Грядки этажа: {0} | {1} | до отключения {2} с.",
                ["BatchActive"] = "выполняется",
                ["BatchNone"] = "ожидание",
                ["LinkOff"] = "Связь грядок отключена ({0}).",
                ["LinkUnavailable"] = "Связь грядок временно недоступна. Попробуйте /paura.",
                ["LinkRecovered"] = "Остаток прошлого сбора у вас под ногами: {0}.",
                ["LinkArgs"] = "Использование: /plink [h c p] | preview | status | off | help",
                ["SummaryHarvest"] = "собрано {0}",
                ["SummaryClone"] = "клонировано растений: {0}",
                ["SummaryClear"] = "убрано сухих растений: {0}",
                ["SummaryPlant"] = "посажено {0}",
                ["SummarySkipped"] = "пропущено {0}",
                ["SummaryRemaining"] = "свободных мест: {0}",
                ["SummaryDropped"] = "упало под ноги: {0}",
                ["SummaryEmpty"] = "Подходящих растений нет.",
                ["LinkPreview"] = "Связано грядок: {0}. Свободных мест: {1}.",
                ["FarmBusy"] = "Грядки изменились во время сканирования. Повторите.",
                ["LinkNoFarm"] = "Наведите прицел на доступную вам грядку на полу или фундаменте.",
                ["LinkSummary"] = "Грядок: {0} | собрано: {1}, клонировано растений: {2}, убрано сухих растений: {3}, посажено: {4} | пропущено: {5}, свободных мест: {6} | в инвентарь: +{7}, под ноги: {8}. {9}",
                ["ModeSwitch"] = "смена режима",
                ["SeedChanged"] = "смена предмета в руках",
                ["NoSeeds"] = "закончились подходящие семена или клоны",
                ["BatchDone"] = "готово",
                ["BatchInterrupted"] = "прервано",
                ["AreaChanged"] = "изменился доступ или этаж",
                ["DeliveryFailed"] = "не удалось выложить добычу на землю",
                ["AreaTooLarge"] = "превышен лимит в 512 грядок",
                ["Creative"] = "сначала выйдите из режима бесплатного строительства"
            };

            lang.RegisterMessages(en, this, "en");
            lang.RegisterMessages(zh, this, "zh");
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(ru, this, "ru");
        }

        #endregion

        #region Commands & Player Events

        [ChatCommand("paura")]
        private void ChatPaura(BasePlayer player, string command, string[] args) => HandleNearby(player, args);

        private static string[] ToStrings(ConsoleSystem.Arg arg)
        {
            if (arg.Args == null || arg.Args.Length == 0)
            {
                return Array.Empty<string>();
            }
            var result = new string[arg.Args.Length];
            for (int i = 0; i < arg.Args.Length; i++)
            {
                result[i] = arg.Args[i].ToString();
            }
            return result;
        }

        [ConsoleCommand("paura")]
        private void ConsolePaura(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player != null)
            {
                HandleNearby(player, ToStrings(arg));
            }
        }

        [ChatCommand("plink")]
        private void ChatLink(BasePlayer player, string command, string[] args) => HandleFloor(player, args);

        [ConsoleCommand("plink")]
        private void ConsoleLink(ConsoleSystem.Arg arg)
        {
            BasePlayer player = arg.Player();
            if (player != null)
            {
                HandleFloor(player, ToStrings(arg));
            }
        }

        private void HandleNearby(BasePlayer player, string[] args)
        {
            if (player == null || !player.IsConnected)
            {
                return;
            }

            args = args ?? Array.Empty<string>();
            if (args.Length == 1)
            {
                string sub = args[0].ToLowerInvariant();
                if (sub == "help")
                {
                    Say(player, "NearHelpV020");
                    return;
                }
                if (sub == "status")
                {
                    Session current;
                    if (!sessions.TryGetValue(player.userID, out current))
                    {
                        Say(player, "Off", Text(player, "Manual"));
                        return;
                    }
                    double left = Math.Ceiling(Math.Max(0.0, settings.IdleSeconds - (Time.realtimeSinceStartup - current.LastActivity)));
                    Say(player, "Status", DescribeNearby(player, current), current.Radius.ToString("0.#", CultureInfo.InvariantCulture), left);
                    return;
                }
                if (sub == "off")
                {
                    CloseNearby(player.userID, "Manual");
                    return;
                }
            }

            CollectMode collect = CollectMode.None;
            bool plant = false;
            bool explicitMode = false;
            bool radiusSeen = false;
            float radius = settings.DefaultRadius;

            for (int i = 0; i < args.Length; i++)
            {
                string token = args[i].ToLowerInvariant();
                if (token == "h" || token == "harvest")
                {
                    if (collect != CollectMode.None) { Say(player, "InvalidArgs"); return; }
                    collect = CollectMode.Harvest;
                    explicitMode = true;
                }
                else if (token == "c" || token == "clone")
                {
                    if (collect != CollectMode.None) { Say(player, "InvalidArgs"); return; }
                    collect = CollectMode.Clone;
                    explicitMode = true;
                }
                else if (token == "p" || token == "plant")
                {
                    if (plant) { Say(player, "InvalidArgs"); return; }
                    plant = true;
                    explicitMode = true;
                }
                else
                {
                    float parsed;
                    if (radiusSeen ||
                        !float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) ||
                        float.IsNaN(parsed) || float.IsInfinity(parsed) ||
                        parsed < settings.MinimumRadius || parsed > settings.MaximumRadius)
                    {
                        Say(player, "InvalidArgs");
                        return;
                    }
                    radius = parsed;
                    radiusSeen = true;
                }
            }

            Item held = player.GetActiveItem();
            if (held != null && !IsPlantable(held))
            {
                Say(player, "NeedEmptyOrSeed");
                return;
            }

            if (!explicitMode)
            {
                collect = CollectMode.Harvest;
                plant = held != null;
            }

            if (plant && held == null)
            {
                Say(player, "NeedSeed");
                return;
            }

            if (collect == CollectMode.Clone && TakeClonesMethod == null)
            {
                Say(player, "CloneUnavailable");
                return;
            }

            Session session;
            if (!sessions.TryGetValue(player.userID, out session))
            {
                session = new Session
                {
                    Player = player,
                    LastActivity = Time.realtimeSinceStartup,
                    LastFullNotice = -100f
                };
                sessions[player.userID] = session;
            }

            DisableFloor(player.userID, "ModeSwitch", false);
            session.Player = player;
            session.Collect = collect;
            session.Plant = plant;
            session.Radius = radius;
            session.LastSeedKey = plant ? SeedKey(held) : null;
            session.PreferredBeltSlot = held != null ? held.position : -1;

            EnsureAuraTimer();
            Say(player, "Started", DescribeNearby(player, session), radius.ToString("0.#", CultureInfo.InvariantCulture));
        }

        private void HandleFloor(BasePlayer player, string[] args)
        {
            if (player == null || !player.IsConnected || player.IsDead())
            {
                return;
            }

            args = args ?? Array.Empty<string>();
            if (args.Length > 0 &&
                (args[0].Equals("near", StringComparison.OrdinalIgnoreCase) ||
                 args[0].Equals("aura", StringComparison.OrdinalIgnoreCase)))
            {
                HandleNearby(player, Slice(args, 1));
                return;
            }

            if (args.Length > 0 && args[0].Equals("floor", StringComparison.OrdinalIgnoreCase))
            {
                args = Slice(args, 1);
            }

            if (args.Length == 1)
            {
                string sub = args[0].ToLowerInvariant();
                if (sub == "help")
                {
                    Say(player, "LinkHelpV021");
                    return;
                }
                if (sub == "off")
                {
                    DisableFloor(player.userID, "Manual", true);
                    CloseNearby(player.userID, "Manual");
                    return;
                }
                if (sub == "status")
                {
                    FloorMode mode;
                    if (floors.TryGetValue(player.userID, out mode))
                    {
                        double left = Math.Max(0.0, Math.Ceiling(settings.IdleSeconds - (Time.realtimeSinceStartup - mode.LastActivity)));
                        Say(player, "LinkStatusV021",
                            DescribeFloor(player, mode.Actions),
                            Text(player, batches.ContainsKey(player.userID) ? "BatchActive" : "BatchNone"),
                            left);
                    }
                    else if (sessions.ContainsKey(player.userID))
                    {
                        HandleNearby(player, new[] { "status" });
                    }
                    else
                    {
                        Say(player, "LinkOff", Text(player, "Manual"));
                    }
                    return;
                }
                if (sub == "preview")
                {
                    PreviewFloor(player);
                    return;
                }
            }

            LinkAction actions = 0;
            for (int i = 0; i < args.Length; i++)
            {
                string token = args[i].ToLowerInvariant();
                LinkAction action;
                if (token == "h" || token == "harvest") action = LinkAction.Harvest | LinkAction.Clear;
                else if (token == "c" || token == "clone") action = LinkAction.Clone;
                else if (token == "p" || token == "plant") action = LinkAction.Plant;
                else { Say(player, "LinkArgs"); return; }

                if ((actions & action) != 0)
                {
                    Say(player, "LinkArgs");
                    return;
                }
                actions |= action;
            }

            if (!linkingReady)
            {
                Say(player, "LinkUnavailable");
                return;
            }

            if (actions == 0)
            {
                actions = LinkAction.Harvest | LinkAction.Clone | LinkAction.Plant | LinkAction.Clear;
            }

            FloorMode previous;
            float lastActivity = floors.TryGetValue(player.userID, out previous)
                ? previous.LastActivity
                : Time.realtimeSinceStartup;

            CloseNearby(player.userID, "ModeSwitch");
            DisableFloor(player.userID, "ModeSwitch", false);
            floors[player.userID] = new FloorMode
            {
                Player = player,
                Actions = actions,
                LastActivity = lastActivity
            };

            EnsureFloorTimer();
            Say(player, "LinkOnV021", DescribeFloor(player, actions));
        }

        private void OnActiveItemChanged(BasePlayer player, Item oldItem, Item newItem)
        {
            if (player == null || (batches.Count == 0 && sessions.Count == 0))
            {
                return;
            }

            FloorItemChanged(player, oldItem, newItem);

            Session session;
            if (!sessions.TryGetValue(player.userID, out session))
            {
                return;
            }

            if (session.Plant &&
                (session.Building || Time.realtimeSinceStartup - session.LastBuildAttempt < 0.2f) &&
                IsSeedOrCloneType(oldItem) &&
                (oldItem.IsRemoved() || oldItem.amount <= 0))
            {
                NextTick(() =>
                {
                    Session current;
                    if (!sessions.TryGetValue(player.userID, out current) || current != session)
                    {
                        return;
                    }

                    if (TryRefillNearby(session))
                    {
                        return;
                    }

                    session.Plant = false;
                    session.LastSeedKey = null;
                    Item active = player.GetActiveItem();
                    if (active == newItem && active != null && !IsSeedOrCloneType(active))
                    {
                        player.UpdateActiveItem(default(ItemId));
                    }
                });
                return;
            }

            if (newItem != null && !IsSeedOrCloneType(newItem))
            {
                CloseNearby(player.userID, "Tool");
                return;
            }

            if (IsPlantable(newItem) && session.Plant)
            {
                session.LastSeedKey = SeedKey(newItem);
                session.PreferredBeltSlot = newItem.position;
            }
        }

        private void OnPlayerDeath(BasePlayer player, HitInfo info)
        {
            if (player == null)
            {
                return;
            }

            DisableFloor(player.userID, "Death", true);
            CloseNearby(player.userID, "Death");
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null)
            {
                return;
            }

            FloorMode mode;
            if (floors.TryGetValue(player.userID, out mode) && ReferenceEquals(mode.Player, player))
            {
                DisableFloor(player.userID, "Manual", false);
            }

            Session session;
            if (sessions.TryGetValue(player.userID, out session) && ReferenceEquals(session.Player, player))
            {
                sessions.Remove(player.userID);
                EnsureAuraTimer();
            }
        }

        private void CloseNearby(ulong userId, string reasonKey)
        {
            Session session;
            if (!sessions.TryGetValue(userId, out session))
            {
                return;
            }

            sessions.Remove(userId);
            EnsureAuraTimer();

            if (session.Player != null && session.Player.IsConnected)
            {
                Say(session.Player, "Off", Text(session.Player, reasonKey));
            }
        }

        private void DisableFloor(ulong userId, string reasonKey, bool notice)
        {
            FloorMode mode;
            if (!floors.TryGetValue(userId, out mode))
            {
                return;
            }

            floors.Remove(userId);
            pendingTriggers.Remove(userId);

            Batch batch;
            if (batches.TryGetValue(userId, out batch))
            {
                FinishBatch(batch, reasonKey);
            }

            EnsureFloorTimer();
            if (notice && mode.Player != null && mode.Player.IsConnected)
            {
                Say(mode.Player, "LinkOff", Text(mode.Player, reasonKey));
            }
        }

        #endregion

        #region Nearby Aura (/paura)

        private void ScanNearbySessions()
        {
            if (sessions.Count == 0)
            {
                EnsureAuraTimer();
                return;
            }

            idBuffer.Clear();
            foreach (ulong id in sessions.Keys)
            {
                idBuffer.Add(id);
            }

            for (int i = 0; i < idBuffer.Count; i++)
            {
                Session session;
                if (sessions.TryGetValue(idBuffer[i], out session))
                {
                    ScanNearbyPlayer(idBuffer[i], session);
                }
            }

            EnsureAuraTimer();
        }

        private void ScanNearbyPlayer(ulong ownerId, Session session)
        {
            BasePlayer player = session.Player;
            if (player == null || !player.IsConnected)
            {
                sessions.Remove(ownerId);
                return;
            }

            if (player.IsDead())
            {
                CloseNearby(ownerId, "Death");
                return;
            }

            Item held = player.GetActiveItem();
            if (held != null && !IsSeedOrCloneType(held))
            {
                CloseNearby(ownerId, "Tool");
                return;
            }

            if (Time.realtimeSinceStartup - session.LastActivity >= settings.IdleSeconds)
            {
                CloseNearby(ownerId, "Idle");
                return;
            }

            if (session.Plant && !IsPlantable(held) && session.LastSeedKey != null)
            {
                TryRefillNearby(session);
            }

            planterBuffer.Clear();
            Vis.Entities(player.transform.position, session.Radius + settings.SearchMargin, planterBuffer);
            if (planterBuffer.Count == 0)
            {
                return;
            }

            Vector3 origin = player.transform.position;
            planterBuffer.Sort((a, b) =>
            {
                float da = a == null || a.IsDestroyed ? float.MaxValue : Vector3.SqrMagnitude(a.transform.position - origin);
                float db = b == null || b.IsDestroyed ? float.MaxValue : Vector3.SqrMagnitude(b.transform.position - origin);
                return da.CompareTo(db);
            });

            int operations = 0;
            int maxOps = settings.OperationsPerScan;
            for (int i = 0; i < planterBuffer.Count && operations < maxOps; i++)
            {
                PlanterBox planter = planterBuffer[i];
                if (!CanUse(player, planter))
                {
                    continue;
                }

                if (session.Collect != CollectMode.None && planter.children != null)
                {
                    cropBuffer.Clear();
                    for (int j = 0; j < planter.children.Count; j++)
                    {
                        var crop = planter.children[j] as GrowableEntity;
                        if (crop != null && !crop.IsDestroyed)
                        {
                            cropBuffer.Add(crop);
                        }
                    }

                    cropBuffer.Sort((a, b) =>
                        Vector3.SqrMagnitude(a.transform.position - origin)
                            .CompareTo(Vector3.SqrMagnitude(b.transform.position - origin)));

                    for (int j = 0; j < cropBuffer.Count && operations < maxOps; j++)
                    {
                        if (!IsSessionValid(session))
                        {
                            return;
                        }

                        automaticDepth++;
                        try
                        {
                            operations += CollectNearbyCrop(session, planter, cropBuffer[j], maxOps - operations);
                        }
                        finally
                        {
                            automaticDepth--;
                        }
                    }
                }

                if (session.Plant && operations < maxOps && IsSessionValid(session))
                {
                    automaticDepth++;
                    try
                    {
                        operations += PlantNearbyPlanter(session, planter, maxOps - operations);
                    }
                    finally
                    {
                        automaticDepth--;
                    }
                }
            }
        }

        private bool IsSessionValid(Session session)
        {
            BasePlayer player = session.Player;
            Session current;
            if (player == null || !player.IsConnected || player.IsDead() ||
                !sessions.TryGetValue(player.userID, out current) || current != session)
            {
                return false;
            }

            if (Time.realtimeSinceStartup - session.LastActivity >= settings.IdleSeconds)
            {
                CloseNearby(player.userID, "Idle");
                return false;
            }

            Item active = player.GetActiveItem();
            return active == null || IsSeedOrCloneType(active);
        }

        private int CollectNearbyCrop(Session session, PlanterBox planter, GrowableEntity crop, int limit)
        {
            BasePlayer player = session.Player;
            if (limit <= 0 || session.Collect == CollectMode.None || !CanUse(player, planter) ||
                crop == null || crop.IsDestroyed || crop.GetParentEntity() != planter ||
                !InReach(player, crop, session.Radius))
            {
                return 0;
            }

            if (session.Collect == CollectMode.Harvest)
            {
                if (crop.State == PlantProperties.State.Dying)
                {
                    return TryClearNearbyCrop(session, planter, crop) ? 1 : 0;
                }
                if (crop.State != PlantProperties.State.Ripe)
                {
                    return 0;
                }
            }
            else if (!crop.CanClone(player) || TakeClonesMethod == null)
            {
                return 0;
            }

            if (!CanCollectSafely(player))
            {
                WarnFull(session);
                return 0;
            }

            int before = MainBeltAmount(player);
            if (session.Collect == CollectMode.Harvest)
            {
                crop.PickFruit(player);
            }
            else
            {
                try
                {
                    singleArg[0] = player;
                    TakeClonesMethod.Invoke(crop, singleArg);
                }
                catch (Exception ex)
                {
                    PrintError("TakeClones failed: " + ex);
                    CloseNearby(player.userID, "CloneUnavailable");
                    return 0;
                }
            }

            if (MainBeltAmount(player) <= before)
            {
                return 0;
            }

            session.LastActivity = Time.realtimeSinceStartup;
            if (session.Collect == CollectMode.Harvest && limit > 1 && TryClearNearbyCrop(session, planter, crop))
            {
                return 2;
            }
            return 1;
        }

        private bool TryClearNearbyCrop(Session session, PlanterBox planter, GrowableEntity crop)
        {
            BasePlayer player = session.Player;
            if (session.Collect != CollectMode.Harvest || crop == null || crop.IsDestroyed ||
                crop.State != PlantProperties.State.Dying || crop.Properties == null || crop.Properties.removeDyingItem == null ||
                crop.GetParentEntity() != planter || !CanUse(player, planter) ||
                !InReach(player, crop, session.Radius))
            {
                return false;
            }

            if (!CanCollectSafely(player))
            {
                WarnFull(session);
                return false;
            }

            crop.RemoveDying(player);
            if (!crop.IsDestroyed)
            {
                return false;
            }

            session.LastActivity = Time.realtimeSinceStartup;
            return true;
        }

        private int PlantNearbyPlanter(Session session, PlanterBox planter, int limit)
        {
            BasePlayer player = session.Player;
            var planner = player.GetHeldEntity() as Planner;
            if (planner == null)
            {
                return 0;
            }

            Item item = planner.GetItem();
            if (!IsPlantable(item) || planner.GetDeployable() == null)
            {
                return 0;
            }

            Construction construction = PrefabAttribute.server.Find<Construction>(planner.GetDeployable().prefabID);
            if (construction == null || construction.allSockets == null)
            {
                return 0;
            }

            Socket_Base maleSocket = null;
            for (int i = 0; i < construction.allSockets.Length; i++)
            {
                if (construction.allSockets[i] != null && construction.allSockets[i].male)
                {
                    maleSocket = construction.allSockets[i];
                    break;
                }
            }
            if (maleSocket == null)
            {
                return 0;
            }

            Socket_Base[] sockets = PrefabAttribute.server.FindAll<Socket_Base>(planter.prefabID);
            if (sockets == null)
            {
                return 0;
            }

            int planted = 0;
            for (int i = 0; i < sockets.Length && planted < limit; i++)
            {
                Socket_Base socket = sockets[i];
                if (socket == null || !socket.female || !CanUse(player, planter))
                {
                    continue;
                }

                Vector3 position = planter.transform.TransformPoint(socket.worldPosition);
                if (!InReach(player, planter, position, session.Radius))
                {
                    continue;
                }

                item = player.GetActiveItem();
                planner = player.GetHeldEntity() as Planner;
                if (planner == null || !IsPlantable(item) || planner.GetItem() != item)
                {
                    break;
                }

                session.LastSeedKey = SeedKey(item);
                session.PreferredBeltSlot = item.position;
                int beforeChildren = planter.children == null ? 0 : planter.children.Count;
                int beforeAmount = item.amount;

                var target = new Construction.Target
                {
                    entity = planter,
                    ray = new Ray(position + Vector3.up, Vector3.down),
                    onTerrain = false,
                    position = position,
                    normal = Vector3.up,
                    rotation = Vector3.zero,
                    player = player,
                    valid = true,
                    socket = socket,
                    buildingBlocked = true
                };

                Construction.Placement placement = maleSocket.DoPlacement(target);
                if (!maleSocket.CheckSocketMods(ref placement))
                {
                    continue;
                }

                session.LastBuildAttempt = Time.realtimeSinceStartup;
                session.Building = true;
                try
                {
                    planner.DoBuild(target, construction);
                }
                finally
                {
                    session.Building = false;
                }

                int afterChildren = planter.children == null ? 0 : planter.children.Count;
                if (afterChildren > beforeChildren && (item.IsRemoved() || item.amount < beforeAmount))
                {
                    planted++;
                    session.LastActivity = Time.realtimeSinceStartup;
                    if (player.GetActiveItem() == null)
                    {
                        TryRefillNearby(session);
                    }
                }
            }

            return planted;
        }

        private bool TryRefillNearby(Session session)
        {
            BasePlayer player = session.Player;
            if (session.LastSeedKey == null)
            {
                return false;
            }

            if (SeedKey(player.GetActiveItem()) == session.LastSeedKey)
            {
                return true;
            }

            Item candidate = FindMatchingItem(player.inventory.containerBelt, session.LastSeedKey)
                ?? FindMatchingItem(player.inventory.containerMain, session.LastSeedKey);
            if (candidate == null)
            {
                return false;
            }

            if (candidate.parent != player.inventory.containerBelt)
            {
                if (session.PreferredBeltSlot < 0 ||
                    !candidate.MoveToContainer(player.inventory.containerBelt, session.PreferredBeltSlot))
                {
                    return false;
                }
            }

            player.UpdateActiveItem(candidate.uid);
            return player.GetActiveItem() == candidate;
        }

        private void WarnFull(Session session)
        {
            if (Time.realtimeSinceStartup - session.LastFullNotice < settings.FullNoticeCooldownSeconds)
            {
                return;
            }

            session.LastFullNotice = Time.realtimeSinceStartup;
            Say(session.Player, "Full");
        }

        #endregion

        #region Floor Linking (/plink) & Harmony Callbacks

        private void TouchFloor(FloorMode mode)
        {
            FloorMode current;
            if (mode?.Player != null && floors.TryGetValue(mode.Player.userID, out current) && current == mode)
            {
                mode.LastActivity = Time.realtimeSinceStartup;
            }
        }

        private Trigger CaptureTrigger(GrowableEntity crop, BasePlayer player, LinkAction action)
        {
            FloorMode mode;
            if (automaticDepth != 0 || player == null || player.IsNpc || !player.IsConnected || player.IsDead() ||
                !floors.TryGetValue(player.userID, out mode) || (mode.Actions & action) == 0 ||
                crop == null || crop.IsDestroyed)
            {
                return null;
            }

            var root = crop.GetParentEntity() as PlanterBox;
            BuildingPrivlidge cupboard;
            if (!TryRootAccess(player, root, out cupboard) || !InReach(player, crop, settings.TriggerReach))
            {
                return null;
            }

            string key = CropKey(crop);
            if (key == null)
            {
                return null;
            }

            var trigger = new Trigger
            {
                Mode = mode,
                Player = player,
                Root = root,
                Crop = crop,
                Action = action,
                Key = key,
                Harvests = HarvestCount(crop),
                InventoryBefore = CarriedAmount(player),
                PreviousOutput = activeDelivery,
                Output = new Delivery { Player = player },
                RootCupboard = cupboard
            };
            activeDelivery = trigger.Output;
            return trigger;
        }

        private static void FruitPre(GrowableEntity __instance, BasePlayer player, bool eat, out Trigger __state)
        {
            PlantLink p = linkInstance;
            __state = p != null && p.floors.Count > 0 && p.automaticDepth == 0 && !eat && __instance.State == PlantProperties.State.Ripe
                ? p.CaptureTrigger(__instance, player, LinkAction.Harvest)
                : null;
        }

        private static void ClonePre(GrowableEntity __instance, BasePlayer player, out Trigger __state)
        {
            PlantLink p = linkInstance;
            __state = p != null && p.floors.Count > 0 && p.automaticDepth == 0 && __instance.CanClone(player)
                ? p.CaptureTrigger(__instance, player, LinkAction.Clone)
                : null;
        }

        private static void ClearPre(GrowableEntity __instance, BasePlayer receiver, out Trigger __state)
        {
            PlantLink p = linkInstance;
            __state = p != null && p.floors.Count > 0 && p.automaticDepth == 0 && __instance.State == PlantProperties.State.Dying
                ? p.CaptureTrigger(__instance, receiver, LinkAction.Clear)
                : null;
        }

        private static Exception CollectFinal(GrowableEntity __instance, Trigger __state, Exception __exception)
        {
            if (__state == null)
            {
                return __exception;
            }

            PlantLink p = linkInstance;
            try
            {
                if (p != null)
                {
                    bool success = __state.Action == LinkAction.Harvest
                        ? HarvestCount(__instance) > __state.Harvests
                        : __instance.IsDestroyed;
                    if (success)
                    {
                        p.TouchFloor(__state.Mode);
                    }
                    if (__exception == null && success)
                    {
                        p.QueueTrigger(__state);
                    }
                }
            }
            finally
            {
                activeDelivery = __state.PreviousOutput;
            }
            return __exception;
        }

        private static void BuildPre(Planner __instance, Construction.Target target, out Trigger __state)
        {
            __state = null;
            PlantLink p = linkInstance;
            if (p == null || p.floors.Count == 0 || p.automaticDepth != 0)
            {
                return;
            }

            BasePlayer player = __instance.GetOwnerPlayer();
            FloorMode mode;
            var root = target.entity as PlanterBox;
            Item item = __instance.GetItem();
            BuildingPrivlidge cupboard;
            if (player == null || !player.IsConnected || player.IsDead() ||
                !p.floors.TryGetValue(player.userID, out mode) || (mode.Actions & LinkAction.Plant) == 0 ||
                !TryRootAccess(player, root, out cupboard) || !IsPlantable(item) ||
                target.socket == null || !target.socket.female)
            {
                return;
            }

            __state = new Trigger
            {
                Mode = mode,
                Player = player,
                Root = root,
                Action = LinkAction.Plant,
                Key = SeedKey(item),
                Seed = item,
                SeedAmount = item.amount,
                BeltSlot = item.position,
                RootCupboard = cupboard
            };
        }

        private static Exception BuildFinal(BaseEntity __result, Trigger __state, Exception __exception)
        {
            if (__state == null)
            {
                return __exception;
            }

            PlantLink p = linkInstance;
            if (p == null || __exception != null || !(__result is GrowableEntity) || __result.IsDestroyed ||
                __result.GetParentEntity() != __state.Root ||
                (!__state.Seed.IsRemoved() && __state.Seed.amount >= __state.SeedAmount))
            {
                return __exception;
            }

            __state.Crop = (GrowableEntity)__result;
            __state.SelectedAfter = __state.Player.GetActiveItem();
            p.TouchFloor(__state.Mode);
            p.QueueTrigger(__state);
            return __exception;
        }

        private static void GivePre(BasePlayer __instance, Item item)
        {
            Delivery context = activeDelivery;
            if (context != null && context.Player == __instance && item != null)
            {
                context.NativeItems.Add(item);
            }
        }

        private static void DropPre(Item __instance, ref Vector3 vPos, ref Vector3 vVelocity, out int __state)
        {
            __state = 0;
            Delivery context = activeDelivery;
            if (context == null || context.Player == null || __instance == null || __instance.amount <= 0)
            {
                return;
            }

            float offset = linkInstance != null ? linkInstance.settings.DropHeightOffset : 0.25f;
            Vector3 footPos = context.Player.transform.position + Vector3.up * offset;
            if (!context.NativeItems.Contains(__instance) && Vector3.Distance(vPos, footPos) > 0.01f)
            {
                return;
            }

            __state = __instance.amount;
            vPos = footPos;
            vVelocity = Vector3.zero;
        }

        private static Exception DropFinal(Item __instance, BaseEntity __result, int __state, Exception __exception)
        {
            if (__state <= 0)
            {
                return __exception;
            }

            Delivery context = activeDelivery;
            PlantLink p = linkInstance;
            if (context == null || p == null)
            {
                return __exception;
            }

            if (__result != null)
            {
                context.Dropped += __state;
                return __exception;
            }

            context.Failed = true;
            if (__instance != null && !__instance.IsRemoved() && __instance.parent == null && __instance.amount > 0)
            {
                if (p.failedDropItems.Add(__instance))
                {
                    p.failedDrops.Add(new FailedDrop
                    {
                        Item = __instance,
                        Player = context.Player,
                        Position = context.Player.transform.position + Vector3.up * p.settings.DropHeightOffset
                    });
                    p.EnsureFloorTimer();
                }
                p.PrintError("PlantLink output drop failed; batch stopped and item queued for retry.");
            }
            else
            {
                p.PrintError("PlantLink output drop failed; batch stopped.");
            }

            return __exception;
        }

        private bool IsScopedTarget(Construction.Target target, Construction component)
        {
            PlantScope scope = activePlantScope;
            return scope != null &&
                   automaticDepth > 0 &&
                   scope.Component == component &&
                   target.player == scope.Batch.Trigger.Player &&
                   target.entity == scope.Target.entity &&
                   target.socket == scope.Target.socket &&
                   target.valid &&
                   Vector3.SqrMagnitude(target.position - scope.Target.position) < 0.001f &&
                   ValidBatch(scope.Batch) &&
                   CanUseOwnedFloor(target.player, target.entity as PlanterBox) &&
                   SeedKey(scope.Planner.GetItem()) == scope.Batch.Trigger.Key;
        }

        private static bool PlannerLosPre(Construction.Target target, Construction component, ref bool __result)
        {
            if (activePlantScope == null || linkInstance == null || !linkInstance.IsScopedTarget(target, component))
            {
                return true;
            }
            __result = true;
            return false;
        }

        private static bool PlacementLosPre(Construction construction, Construction.Target target, ref bool __result)
        {
            if (activePlantScope == null || linkInstance == null || !linkInstance.IsScopedTarget(target, construction))
            {
                return true;
            }
            __result = true;
            return false;
        }

        private static void PlacementPre(Construction common, ref Construction.Target target, out bool __state)
        {
            PlantScope scope = activePlantScope;
            if (scope == null)
            {
                __state = false;
                return;
            }

            __state = scope.DistanceAllowed;
            scope.DistanceAllowed = linkInstance != null && linkInstance.IsScopedTarget(target, common);
        }

        private static Exception PlacementFinal(bool __state, Exception __exception)
        {
            PlantScope scope = activePlantScope;
            if (scope != null)
            {
                scope.DistanceAllowed = __state;
            }
            return __exception;
        }

        private static float PlacementDistance(Vector3 a, Vector3 b)
        {
            PlantScope scope = activePlantScope;
            if (scope != null && scope.DistanceAllowed &&
                Vector3.Distance(a, scope.Target.GetWorldPosition()) < 0.5f)
            {
                return 0f;
            }
            return Vector3.Distance(a, b);
        }

        private static IEnumerable<CodeInstruction> PlacementDistancePatch(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            MethodInfo distance = AccessTools.Method(typeof(Vector3), "Distance", new[] { typeof(Vector3), typeof(Vector3) });
            FieldInfo field = AccessTools.Field(typeof(Construction), "maxplaceDistance");
            int changed = 0;

            for (int i = 0; i + 2 < code.Count; i++)
            {
                if (code[i].Calls(distance) && code[i + 2].LoadsField(field))
                {
                    code[i].operand = AccessTools.Method(typeof(PlantLink), nameof(PlacementDistance));
                    changed++;
                }
            }

            if (changed != 1)
            {
                throw new InvalidOperationException("Construction placement distance IL changed; floor mode stays disabled.");
            }
            return code;
        }

        private void QueueTrigger(Trigger trigger)
        {
            ulong userId = trigger.Player.userID;
            if (batches.ContainsKey(userId) || pendingTriggers.ContainsKey(userId))
            {
                return;
            }

            pendingTriggers[userId] = trigger;
            NextTick(() =>
            {
                Trigger current;
                if (!pendingTriggers.TryGetValue(userId, out current) || current != trigger)
                {
                    return;
                }
                pendingTriggers.Remove(userId);
                BeginBatch(trigger);
            });
        }

        private void BeginBatch(Trigger trigger)
        {
            BasePlayer player = trigger.Player;
            FloorMode mode;
            if (!linkingReady || player == null || !player.IsConnected || player.IsDead() ||
                !floors.TryGetValue(player.userID, out mode) || mode != trigger.Mode ||
                batches.ContainsKey(player.userID))
            {
                return;
            }

            bool tooLarge;
            List<Geometry> area = DiscoverFloor(player, trigger.Root, trigger, out tooLarge);
            if (tooLarge || area == null || area.Count == 0)
            {
                Say(player, tooLarge ? "AreaTooLarge" : "LinkNoFarm");
                return;
            }

            Geometry rootGeom = area[0];
            for (int i = 0; i < area.Count; i++)
            {
                if (area[i].Planter == trigger.Root)
                {
                    rootGeom = area[i];
                    break;
                }
            }

            var batch = new Batch
            {
                Trigger = trigger,
                Building = rootGeom.Building,
                Height = rootGeom.Height,
                Started = Time.realtimeSinceStartup,
                DiscoveredArea = area,
                Planters = area.Count,
                BeltSlot = trigger.BeltSlot
            };

            for (int i = 0; i < area.Count; i++)
            {
                batch.Area[area[i].Planter] = area[i];
            }

            if (trigger.Action == LinkAction.Plant)
            {
                batch.Planted = 1;
                batch.NaturalExhaustion = trigger.Seed.IsRemoved() || trigger.Seed.amount <= 0;
                batch.ExpectedAfterExhaustion = trigger.SelectedAfter;
                if (player.GetActiveItem() != trigger.SelectedAfter)
                {
                    batch.StopReason = "SeedChanged";
                }
                if (player.IsInCreativeMode)
                {
                    batch.StopReason = "Creative";
                }

                for (int i = 0; i < area.Count; i++)
                {
                    PlanterBox planter = area[i].Planter;
                    Socket_Base[] sockets = PrefabAttribute.server.FindAll<Socket_Base>(planter.prefabID);
                    if (sockets == null)
                    {
                        continue;
                    }

                    for (int j = 0; j < sockets.Length; j++)
                    {
                        Socket_Base socket = sockets[j];
                        if (socket != null && socket.female && !planter.IsOccupied(socket))
                        {
                            batch.Work.Add(new Work { Planter = planter, Socket = socket, Action = LinkAction.Plant });
                        }
                    }
                }
            }
            else
            {
                if (trigger.Action == LinkAction.Harvest) batch.Harvested = 1;
                else if (trigger.Action == LinkAction.Clone) batch.Cloned = 1;
                else batch.Cleared = 1;

                batch.InBag = Math.Max(0, CarriedAmount(player) - trigger.InventoryBefore);
                batch.Dropped = trigger.Output.Dropped;
                if (trigger.Output.Failed)
                {
                    batch.StopReason = "DeliveryFailed";
                }

                for (int i = 0; i < area.Count; i++)
                {
                    PlanterBox planter = area[i].Planter;
                    if (planter.children == null)
                    {
                        continue;
                    }

                    cropBuffer.Clear();
                    for (int j = 0; j < planter.children.Count; j++)
                    {
                        var crop = planter.children[j] as GrowableEntity;
                        if (crop != null && !crop.IsDestroyed)
                        {
                            cropBuffer.Add(crop);
                        }
                    }

                    cropBuffer.Sort((a, b) => a.net.ID.Value.CompareTo(b.net.ID.Value));

                    for (int j = 0; j < cropBuffer.Count; j++)
                    {
                        GrowableEntity crop = cropBuffer[j];
                        if (CropKey(crop) != trigger.Key)
                        {
                            continue;
                        }

                        if (crop == trigger.Crop)
                        {
                            if (trigger.Action == LinkAction.Harvest && crop.State == PlantProperties.State.Dying)
                            {
                                batch.Work.Add(new Work { Planter = planter, Crop = crop, Action = LinkAction.Clear });
                            }
                            continue;
                        }

                        LinkAction action = trigger.Action;
                        if (action == LinkAction.Harvest && crop.State == PlantProperties.State.Dying)
                        {
                            action = LinkAction.Clear;
                        }

                        if ((action == LinkAction.Harvest && crop.State != PlantProperties.State.Ripe) ||
                            (action == LinkAction.Clone && !crop.CanClone(player)) ||
                            (action == LinkAction.Clear && crop.State != PlantProperties.State.Dying))
                        {
                            batch.Skipped++;
                            continue;
                        }

                        batch.Work.Add(new Work { Planter = planter, Crop = crop, Action = action });
                    }
                }
            }

            batches[player.userID] = batch;
            EnsureFloorTimer();
        }

        private void StepFloorWork()
        {
            RetryFailedDrops();
            ExpireIdleFloors();

            if (batches.Count > 0)
            {
                idBuffer.Clear();
                foreach (ulong id in batches.Keys)
                {
                    idBuffer.Add(id);
                }

                int globalAttempts = 0;
                int globalMax = settings.GlobalAttemptsPerWindow;
                int perPlayerMax = settings.AttemptsPerWindow;

                for (int i = 0; i < idBuffer.Count && globalAttempts < globalMax; i++)
                {
                    Batch batch;
                    if (!batches.TryGetValue(idBuffer[i], out batch))
                    {
                        continue;
                    }

                    int attempts = 0;
                    while (attempts < perPlayerMax && globalAttempts < globalMax)
                    {
                        if (!ValidBatch(batch))
                        {
                            FinishBatch(batch, batch.StopReason ?? "AreaChanged");
                            break;
                        }

                        if (batch.Cursor >= batch.Work.Count)
                        {
                            FinishBatch(batch, "BatchDone");
                            break;
                        }

                        Work work = batch.Work[batch.Cursor++];
                        attempts++;
                        globalAttempts++;

                        if (!ValidWork(batch, work))
                        {
                            batch.Skipped++;
                        }
                        else if (work.Action == LinkAction.Plant)
                        {
                            PlantLinked(batch, work);
                        }
                        else
                        {
                            CollectLinked(batch, work);
                        }
                    }
                }
            }

            EnsureFloorTimer();
        }

        private void ExpireIdleFloors()
        {
            if (floors.Count == 0)
            {
                return;
            }

            idBuffer.Clear();
            float now = Time.realtimeSinceStartup;
            foreach (var pair in floors)
            {
                if (now - pair.Value.LastActivity >= settings.IdleSeconds)
                {
                    idBuffer.Add(pair.Key);
                }
            }

            for (int i = 0; i < idBuffer.Count; i++)
            {
                DisableFloor(idBuffer[i], "Idle", true);
            }
        }

        private void RetryFailedDrops()
        {
            for (int i = failedDrops.Count - 1; i >= 0; i--)
            {
                FailedDrop pending = failedDrops[i];
                bool done = pending.Item == null || pending.Item.IsRemoved() ||
                            pending.Item.parent != null || pending.Item.amount <= 0;
                if (!done)
                {
                    Vector3 position = pending.Player != null && pending.Player.IsConnected
                        ? pending.Player.transform.position + Vector3.up * settings.DropHeightOffset
                        : pending.Position;
                    int amount = pending.Item.amount;
                    if (pending.Item.Drop(position, Vector3.zero) != null)
                    {
                        done = true;
                        if (pending.Player != null && pending.Player.IsConnected)
                        {
                            Say(pending.Player, "LinkRecovered", amount);
                        }
                    }
                }

                if (done)
                {
                    int last = failedDrops.Count - 1;
                    failedDrops[i] = failedDrops[last];
                    failedDrops.RemoveAt(last);
                    failedDropItems.Remove(pending.Item);
                }
            }
        }

        private bool ValidBatch(Batch batch)
        {
            BasePlayer player = batch.Trigger.Player;
            FloorMode mode;
            if (player == null || !player.IsConnected || player.IsDead() ||
                !floors.TryGetValue(player.userID, out mode) || mode != batch.Trigger.Mode ||
                batch.StopReason != null ||
                Time.realtimeSinceStartup - mode.LastActivity >= settings.IdleSeconds ||
                Time.realtimeSinceStartup - batch.Started > settings.BatchTimeoutSeconds ||
                !ValidRootAccess(batch.Trigger))
            {
                return false;
            }

            Geometry root = ReadGeometry(batch.Trigger.Root, false);
            Geometry original;
            return root != null &&
                   batch.Area.TryGetValue(batch.Trigger.Root, out original) &&
                   Vector3.Distance(root.Position, original.Position) <= settings.PlanterMoveTolerance &&
                   Quaternion.Angle(root.Rotation, original.Rotation) <= settings.PlanterRotationTolerance &&
                   root.Building == batch.Building &&
                   Math.Abs(root.Height - batch.Height) <= settings.FloorTolerance;
        }

        private bool ValidWork(Batch batch, Work work)
        {
            if (!CanUseOwnedFloor(batch.Trigger.Player, work.Planter))
            {
                return false;
            }

            Geometry node = ReadGeometry(work.Planter, false);
            Geometry original;
            return node != null &&
                   batch.Area.TryGetValue(work.Planter, out original) &&
                   Vector3.Distance(node.Position, original.Position) <= settings.PlanterMoveTolerance &&
                   Quaternion.Angle(node.Rotation, original.Rotation) <= settings.PlanterRotationTolerance &&
                   node.Building == batch.Building &&
                   Math.Abs(node.Height - batch.Height) <= settings.FloorTolerance;
        }

        private void CollectLinked(Batch batch, Work work)
        {
            GrowableEntity crop = work.Crop;
            BasePlayer player = batch.Trigger.Player;
            if (crop == null || crop.IsDestroyed || crop.GetParentEntity() != work.Planter ||
                CropKey(crop) != batch.Trigger.Key ||
                (work.Action == LinkAction.Harvest && crop.State != PlantProperties.State.Ripe) ||
                (work.Action == LinkAction.Clone && !crop.CanClone(player)) ||
                (work.Action == LinkAction.Clear && (crop.State != PlantProperties.State.Dying || crop.Properties.removeDyingItem == null)))
            {
                batch.Skipped++;
                return;
            }

            int before = CarriedAmount(player);
            int harvests = HarvestCount(crop);
            Delivery previous = activeDelivery;
            var output = new Delivery { Player = player };
            activeDelivery = output;
            automaticDepth++;

            try
            {
                if (work.Action == LinkAction.Harvest)
                {
                    crop.PickFruit(player);
                }
                else if (work.Action == LinkAction.Clone)
                {
                    singleArg[0] = player;
                    TakeClonesMethod.Invoke(crop, singleArg);
                }
                else
                {
                    crop.RemoveDying(player);
                }
            }
            catch (Exception ex)
            {
                PrintError("PlantLink collection failed: " + ex.Message);
                batch.StopReason = "BatchInterrupted";
            }
            finally
            {
                automaticDepth--;
                activeDelivery = previous;
            }

            batch.InBag += Math.Max(0, CarriedAmount(player) - before);
            batch.Dropped += output.Dropped;
            if (output.Failed)
            {
                batch.StopReason = "DeliveryFailed";
            }

            bool success = work.Action == LinkAction.Harvest ? HarvestCount(crop) > harvests : crop.IsDestroyed;
            if (!success)
            {
                batch.Skipped++;
                return;
            }

            TouchFloor(batch.Trigger.Mode);
            if (work.Action == LinkAction.Harvest)
            {
                batch.Harvested++;
                if (!crop.IsDestroyed && crop.State == PlantProperties.State.Dying)
                {
                    batch.Work.Insert(batch.Cursor, new Work { Planter = work.Planter, Crop = crop, Action = LinkAction.Clear });
                }
            }
            else if (work.Action == LinkAction.Clone)
            {
                batch.Cloned++;
            }
            else
            {
                batch.Cleared++;
            }
        }

        private bool AcquireSeed(Batch batch)
        {
            BasePlayer player = batch.Trigger.Player;
            Item held = player.GetActiveItem();
            if (SeedKey(held) == batch.Trigger.Key)
            {
                batch.BeltSlot = held.position;
                batch.NaturalExhaustion = false;
                return true;
            }

            if (!batch.NaturalExhaustion)
            {
                batch.StopReason = "SeedChanged";
                return false;
            }

            Item candidate = FindCarriedSeed(player, batch.Trigger.Key);
            if (candidate == null)
            {
                batch.StopReason = "NoSeeds";
                return false;
            }

            if (candidate.parent != player.inventory.containerBelt &&
                !candidate.MoveToContainer(player.inventory.containerBelt, batch.BeltSlot))
            {
                batch.StopReason = "NoSeeds";
                return false;
            }

            player.UpdateActiveItem(candidate.uid);
            if (player.GetActiveItem() != candidate)
            {
                batch.StopReason = "SeedChanged";
                return false;
            }

            batch.NaturalExhaustion = false;
            return true;
        }

        private void PlantLinked(Batch batch, Work work)
        {
            if (work.Planter.IsOccupied(work.Socket))
            {
                batch.Skipped++;
                return;
            }

            if (!AcquireSeed(batch))
            {
                batch.Cursor--;
                return;
            }

            BasePlayer player = batch.Trigger.Player;
            var planner = player.GetHeldEntity() as Planner;
            Item seed = player.GetActiveItem();
            if (player.IsInCreativeMode || planner == null || !IsPlantable(seed) ||
                planner.GetItem() != seed || planner.GetDeployable() == null)
            {
                batch.StopReason = player.IsInCreativeMode ? "Creative" : "SeedChanged";
                batch.Cursor--;
                return;
            }

            Construction construction = PrefabAttribute.server.Find<Construction>(planner.GetDeployable().prefabID);
            if (construction == null)
            {
                batch.StopReason = "BatchInterrupted";
                batch.Cursor--;
                return;
            }

            Vector3 position = work.Planter.transform.TransformPoint(work.Socket.worldPosition);
            var target = new Construction.Target
            {
                entity = work.Planter,
                ray = new Ray(position + Vector3.up, Vector3.down),
                position = position,
                normal = Vector3.up,
                rotation = Vector3.zero,
                player = player,
                valid = true,
                socket = work.Socket,
                buildingBlocked = true
            };

            int before = seed.amount;
            PlantScope previous = activePlantScope;
            activePlantScope = new PlantScope
            {
                Batch = batch,
                Planner = planner,
                Component = construction,
                Target = target
            };
            automaticDepth++;

            BaseEntity created = null;
            try
            {
                created = planner.DoBuild(target, construction);
            }
            catch (Exception ex)
            {
                PrintError("PlantLink planting failed: " + ex.Message);
                batch.StopReason = "BatchInterrupted";
            }
            finally
            {
                automaticDepth--;
                activePlantScope = previous;
            }

            bool paid = seed.IsRemoved() || seed.amount < before;
            if (created is GrowableEntity && !created.IsDestroyed && created.GetParentEntity() == work.Planter && paid)
            {
                batch.Planted++;
                TouchFloor(batch.Trigger.Mode);
            }
            else
            {
                batch.Skipped++;
                if (created != null && !paid)
                {
                    batch.StopReason = "BatchInterrupted";
                }
            }

            if (seed.IsRemoved() || seed.amount <= 0)
            {
                batch.NaturalExhaustion = true;
            }
        }

        private void FloorItemChanged(BasePlayer player, Item oldItem, Item newItem)
        {
            Batch batch;
            if (!batches.TryGetValue(player.userID, out batch) || batch.Trigger.Action != LinkAction.Plant)
            {
                return;
            }

            if (activePlantScope?.Batch == batch && IsSeedOrCloneType(oldItem) && (oldItem.IsRemoved() || oldItem.amount <= 0))
            {
                batch.NaturalExhaustion = true;
                batch.ExpectedAfterExhaustion = newItem;
                return;
            }

            if (SeedKey(newItem) == batch.Trigger.Key)
            {
                batch.BeltSlot = newItem.position;
                return;
            }

            if (!batch.NaturalExhaustion || newItem != batch.ExpectedAfterExhaustion)
            {
                batch.StopReason = "SeedChanged";
            }
        }

        private void FinishBatch(Batch batch, string reasonKey)
        {
            if (!batches.Remove(batch.Trigger.Player.userID))
            {
                return;
            }

            batch.Remaining = 0;
            if (batch.Trigger.Action == LinkAction.Plant && batch.DiscoveredArea != null)
            {
                for (int i = 0; i < batch.DiscoveredArea.Count; i++)
                {
                    PlanterBox planter = batch.DiscoveredArea[i].Planter;
                    if (planter != null && !planter.IsDestroyed)
                    {
                        batch.Remaining += CountEmptySockets(planter);
                    }
                }
            }

            BasePlayer player = batch.Trigger.Player;
            if (player != null && player.IsConnected)
            {
                SayBatchSummary(player, batch, reasonKey);
            }
        }

        private void PreviewFloor(BasePlayer player)
        {
            PlanterBox root = null;
            RaycastHit[] hits = Physics.RaycastAll(player.eyes.HeadRay(), settings.TriggerReach, ~0, QueryTriggerInteraction.Ignore);
            if (hits.Length > 0)
            {
                Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
                RaycastHit first = hits[0];
                BaseEntity entity = first.collider.GetComponentInParent<BaseEntity>();
                root = entity as PlanterBox ?? entity?.GetParentEntity() as PlanterBox;
                if (root != null && !InReach(player, root, first.point, settings.TriggerReach))
                {
                    root = null;
                }
            }

            bool tooLarge;
            List<Geometry> area = DiscoverFloor(player, root, null, out tooLarge);
            if (tooLarge)
            {
                Say(player, "AreaTooLarge");
                return;
            }
            if (area == null || area.Count == 0)
            {
                Say(player, "LinkNoFarm");
                return;
            }

            int empty = 0;
            for (int i = 0; i < area.Count; i++)
            {
                PlanterBox planter = area[i].Planter;
                if (CanUseOwnedFloor(player, planter))
                {
                    empty += CountEmptySockets(planter);
                }
            }

            Say(player, "LinkPreview", area.Count, empty);
        }

        #endregion

        #region Floor Geometry & BFS Discovery

        private List<Geometry> DiscoverFloor(BasePlayer player, PlanterBox root, Trigger access, out bool tooLarge)
        {
            tooLarge = false;
            Geometry start = ReadGeometry(root, true);
            if (start == null)
            {
                return null;
            }

            BuildingPrivlidge unusedCupboard;
            if (access == null ? !TryRootAccess(player, root, out unusedCupboard) : !ValidRootAccess(access))
            {
                return null;
            }

            BuildingManager.Building building = BuildingManager.server.GetBuilding(start.Building);
            if (building == null || building.decayEntities == null)
            {
                return null;
            }

            // Snapshot eligible planters synchronously; never hold a live building enumerator across frames.
            var nodes = new List<Geometry>();
            float minY = start.Height - settings.FloorTolerance;
            float maxY = start.Height + settings.FloorTolerance;

            foreach (DecayEntity entity in building.decayEntities)
            {
                var planter = entity as PlanterBox;
                if (planter == null || planter.IsDestroyed || planter.buildingID != start.Building)
                {
                    continue;
                }

                float probeTop = planter.transform.position.y + settings.SupportProbeUp;
                if (probeTop + 0.01f < minY || probeTop - settings.SupportProbeLength - 0.01f > maxY)
                {
                    continue;
                }

                if (!CanUseOwnedFloor(player, planter))
                {
                    continue;
                }

                Geometry node = planter == root ? start : ReadGeometry(planter, true);
                if (node != null && node.Building == start.Building && Math.Abs(node.Height - start.Height) <= settings.FloorTolerance)
                {
                    nodes.Add(node);
                }
            }

            var cells = new Dictionary<long, List<Geometry>>();
            var fallback = new List<Geometry>();
            for (int i = 0; i < nodes.Count; i++)
            {
                IndexFloorNode(cells, fallback, nodes[i]);
            }

            var result = new List<Geometry> { start };
            var seen = new HashSet<PlanterBox> { root };
            var queue = new Queue<Geometry>();
            var visitedCandidates = new HashSet<Geometry>();
            queue.Enqueue(start);

            float maxGap = settings.NeighborGap + 0.0001f;
            while (queue.Count > 0)
            {
                Geometry current = queue.Dequeue();
                visitedCandidates.Clear();

                FloorRange range;
                if (!TryFloorRange(current.Polygon, maxGap, out range))
                {
                    for (int i = 0; i < nodes.Count; i++)
                    {
                        if (!TryVisitNeighbor(current, nodes[i], maxGap, seen, result, queue, out tooLarge))
                        {
                            return null;
                        }
                    }
                    continue;
                }

                for (int i = 0; i < fallback.Count; i++)
                {
                    if (visitedCandidates.Add(fallback[i]) &&
                        !TryVisitNeighbor(current, fallback[i], maxGap, seen, result, queue, out tooLarge))
                    {
                        return null;
                    }
                }

                for (int x = range.MinX; x <= range.MaxX; x++)
                {
                    for (int y = range.MinY; y <= range.MaxY; y++)
                    {
                        List<Geometry> entries;
                        if (!cells.TryGetValue(FloorCell(x, y), out entries))
                        {
                            continue;
                        }

                        for (int i = 0; i < entries.Count; i++)
                        {
                            if (visitedCandidates.Add(entries[i]) &&
                                !TryVisitNeighbor(current, entries[i], maxGap, seen, result, queue, out tooLarge))
                            {
                                return null;
                            }
                        }
                    }
                }
            }

            Vector3 rootPos = root.transform.position;
            result.Sort((a, b) =>
            {
                int cmp = Vector3.SqrMagnitude(a.Planter.transform.position - rootPos)
                    .CompareTo(Vector3.SqrMagnitude(b.Planter.transform.position - rootPos));
                return cmp != 0 ? cmp : a.Planter.net.ID.Value.CompareTo(b.Planter.net.ID.Value);
            });
            return result;
        }

        private bool TryVisitNeighbor(
            Geometry current,
            Geometry candidate,
            float maxGap,
            HashSet<PlanterBox> seen,
            List<Geometry> result,
            Queue<Geometry> queue,
            out bool tooLarge)
        {
            tooLarge = false;
            if (seen.Contains(candidate.Planter) || PolygonGap(current.Polygon, candidate.Polygon) > maxGap)
            {
                return true;
            }

            seen.Add(candidate.Planter);
            result.Add(candidate);
            queue.Enqueue(candidate);
            if (result.Count > settings.MaxLinkedPlanters)
            {
                tooLarge = true;
                return false;
            }
            return true;
        }

        private Geometry ReadGeometry(PlanterBox planter, bool polygon)
        {
            if (planter == null || planter.IsDestroyed)
            {
                return null;
            }

            RaycastHit[] hits = Physics.RaycastAll(
                planter.transform.position + Vector3.up * settings.SupportProbeUp,
                Vector3.down,
                settings.SupportProbeLength,
                ~0,
                QueryTriggerInteraction.Ignore);

            if (hits.Length > 1)
            {
                Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            }

            for (int i = 0; i < hits.Length; i++)
            {
                var block = hits[i].collider.GetComponentInParent<BuildingBlock>();
                if (block == null || block.IsDestroyed ||
                    !(block.ShortPrefabName.Contains("floor") || block.ShortPrefabName.Contains("foundation")))
                {
                    continue;
                }

                uint building = planter.buildingID != 0 ? planter.buildingID : block.buildingID;
                if (building == 0 || block.buildingID != building)
                {
                    return null;
                }

                return new Geometry
                {
                    Planter = planter,
                    Building = building,
                    Height = hits[i].point.y,
                    Polygon = polygon ? Footprint(planter) : null,
                    Position = planter.transform.position,
                    Rotation = planter.transform.rotation
                };
            }

            return null;
        }

        private static Vector2[] Footprint(PlanterBox planter)
        {
            var points = new List<Vector2>(16);
            Collider[] colliders = planter.GetComponentsInChildren<Collider>();
            for (int i = 0; i < colliders.Length; i++)
            {
                Collider col = colliders[i];
                if (!col.enabled || col.isTrigger || col.GetComponentInParent<BaseEntity>() != planter)
                {
                    continue;
                }

                var mesh = col as MeshCollider;
                if (mesh != null && mesh.sharedMesh != null && mesh.sharedMesh.isReadable)
                {
                    Vector3[] verts = mesh.sharedMesh.vertices;
                    for (int v = 0; v < verts.Length; v++)
                    {
                        Vector3 world = mesh.transform.TransformPoint(verts[v]);
                        points.Add(new Vector2(world.x, world.z));
                    }
                }

                var box = col as BoxCollider;
                if (box != null)
                {
                    float minX = box.center.x - box.size.x * 0.5f;
                    float maxX = box.center.x + box.size.x * 0.5f;
                    float minZ = box.center.z - box.size.z * 0.5f;
                    float maxZ = box.center.z + box.size.z * 0.5f;
                    AddBoxCorner(box.transform, minX, box.center.y, minZ, points);
                    AddBoxCorner(box.transform, minX, box.center.y, maxZ, points);
                    AddBoxCorner(box.transform, maxX, box.center.y, minZ, points);
                    AddBoxCorner(box.transform, maxX, box.center.y, maxZ, points);
                }
            }

            Vector2[] result = ConvexHull(points);
            if (result.Length >= 3)
            {
                return result;
            }

            points.Clear();
            Bounds bounds = planter.bounds;
            AddBoxCorner(planter.transform, bounds.min.x, 0f, bounds.min.z, points);
            AddBoxCorner(planter.transform, bounds.min.x, 0f, bounds.max.z, points);
            AddBoxCorner(planter.transform, bounds.max.x, 0f, bounds.min.z, points);
            AddBoxCorner(planter.transform, bounds.max.x, 0f, bounds.max.z, points);
            return ConvexHull(points);
        }

        private static void AddBoxCorner(Transform tr, float x, float y, float z, List<Vector2> points)
        {
            Vector3 world = tr.TransformPoint(new Vector3(x, y, z));
            points.Add(new Vector2(world.x, world.z));
        }

        private static float Cross(Vector2 a, Vector2 b, Vector2 c) =>
            (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);

        private static Vector2[] ConvexHull(List<Vector2> input)
        {
            if (input.Count < 3)
            {
                return input.ToArray();
            }

            input.Sort((a, b) =>
            {
                int cmp = a.x.CompareTo(b.x);
                return cmp != 0 ? cmp : a.y.CompareTo(b.y);
            });

            var unique = new List<Vector2>(input.Count);
            for (int i = 0; i < input.Count; i++)
            {
                if (i == 0 || input[i] != input[i - 1])
                {
                    unique.Add(input[i]);
                }
            }

            if (unique.Count < 3)
            {
                return unique.ToArray();
            }

            var hull = new List<Vector2>(unique.Count * 2);
            for (int i = 0; i < unique.Count; i++)
            {
                Vector2 pt = unique[i];
                while (hull.Count >= 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], pt) <= 0f)
                {
                    hull.RemoveAt(hull.Count - 1);
                }
                hull.Add(pt);
            }

            int lower = hull.Count;
            for (int i = unique.Count - 2; i >= 0; i--)
            {
                Vector2 pt = unique[i];
                while (hull.Count > lower && Cross(hull[hull.Count - 2], hull[hull.Count - 1], pt) <= 0f)
                {
                    hull.RemoveAt(hull.Count - 1);
                }
                hull.Add(pt);
            }

            hull.RemoveAt(hull.Count - 1);
            return hull.ToArray();
        }

        private static float SegmentDistance(Vector2 point, Vector2 a, Vector2 b)
        {
            Vector2 d = b - a;
            float sqr = d.sqrMagnitude;
            float t = sqr < 0.000001f ? 0f : Mathf.Clamp01(Vector2.Dot(point - a, d) / sqr);
            return Vector2.Distance(point, a + d * t);
        }

        private static void ProjectPolygon(Vector2[] polygon, Vector2 axis, out float min, out float max)
        {
            float first = Vector2.Dot(polygon[0], axis);
            min = first;
            max = first;
            for (int i = 1; i < polygon.Length; i++)
            {
                float d = Vector2.Dot(polygon[i], axis);
                if (d < min) min = d;
                if (d > max) max = d;
            }
        }

        private static bool HasSeparatingAxis(Vector2[] edgesFrom, Vector2[] a, Vector2[] b)
        {
            for (int i = 0; i < edgesFrom.Length; i++)
            {
                Vector2 edge = edgesFrom[(i + 1) % edgesFrom.Length] - edgesFrom[i];
                var axis = new Vector2(-edge.y, edge.x);
                float minA, maxA, minB, maxB;
                ProjectPolygon(a, axis, out minA, out maxA);
                ProjectPolygon(b, axis, out minB, out maxB);
                if (maxA < minB || maxB < minA)
                {
                    return true;
                }
            }
            return false;
        }

        private static float PolygonGap(Vector2[] a, Vector2[] b)
        {
            if (a.Length < 3 || b.Length < 3)
            {
                return float.PositiveInfinity;
            }

            if (!HasSeparatingAxis(a, a, b) && !HasSeparatingAxis(b, a, b))
            {
                return 0f;
            }

            float distance = float.PositiveInfinity;
            for (int p = 0; p < a.Length; p++)
            {
                for (int i = 0; i < b.Length; i++)
                {
                    float d = SegmentDistance(a[p], b[i], b[(i + 1) % b.Length]);
                    if (d < distance) distance = d;
                }
            }

            for (int p = 0; p < b.Length; p++)
            {
                for (int i = 0; i < a.Length; i++)
                {
                    float d = SegmentDistance(b[p], a[i], a[(i + 1) % a.Length]);
                    if (d < distance) distance = d;
                }
            }

            return distance;
        }

        private static bool TryFloorRange(Vector2[] polygon, float padding, out FloorRange range)
        {
            range = default(FloorRange);
            if (polygon == null || polygon.Length < 3)
            {
                return false;
            }

            double minX = double.PositiveInfinity;
            double minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity;
            double maxY = double.NegativeInfinity;

            for (int i = 0; i < polygon.Length; i++)
            {
                Vector2 point = polygon[i];
                if (float.IsNaN(point.x) || float.IsNaN(point.y) || float.IsInfinity(point.x) || float.IsInfinity(point.y))
                {
                    return false;
                }
                if (point.x < minX) minX = point.x;
                if (point.y < minY) minY = point.y;
                if (point.x > maxX) maxX = point.x;
                if (point.y > maxY) maxY = point.y;
            }

            double margin = padding <= 0f
                ? 0d
                : padding + 0.001d + Math.Max(Math.Max(Math.Abs(minX), Math.Abs(maxX)), Math.Max(Math.Abs(minY), Math.Abs(maxY))) * 0.000001d;

            minX = Math.Floor((minX - margin) / 4d);
            minY = Math.Floor((minY - margin) / 4d);
            maxX = Math.Floor((maxX + margin) / 4d);
            maxY = Math.Floor((maxY + margin) / 4d);

            if (minX <= int.MinValue || minY <= int.MinValue || maxX >= int.MaxValue || maxY >= int.MaxValue)
            {
                return false;
            }

            long width = (long)maxX - (long)minX + 1;
            long height = (long)maxY - (long)minY + 1;
            if (width > 64 || height > 64 || width * height > 64)
            {
                return false;
            }

            range = new FloorRange
            {
                MinX = (int)minX,
                MaxX = (int)maxX,
                MinY = (int)minY,
                MaxY = (int)maxY
            };
            return true;
        }

        private static long FloorCell(int x, int y) => ((long)x << 32) | (uint)y;

        private static void IndexFloorNode(Dictionary<long, List<Geometry>> cells, List<Geometry> fallback, Geometry node)
        {
            FloorRange range;
            if (!TryFloorRange(node.Polygon, 0f, out range))
            {
                fallback.Add(node);
                return;
            }

            for (int x = range.MinX; x <= range.MaxX; x++)
            {
                for (int y = range.MinY; y <= range.MaxY; y++)
                {
                    long key = FloorCell(x, y);
                    List<Geometry> entries;
                    if (!cells.TryGetValue(key, out entries))
                    {
                        entries = new List<Geometry>();
                        cells[key] = entries;
                    }
                    entries.Add(node);
                }
            }
        }

        #endregion

        #region Shared Helpers

        private static string[] Slice(string[] args, int start)
        {
            if (args == null || start >= args.Length)
            {
                return Array.Empty<string>();
            }

            var result = new string[args.Length - start];
            Array.Copy(args, start, result, 0, result.Length);
            return result;
        }

        private static bool IsSeedOrCloneType(Item item) =>
            item?.info != null &&
            (item.info.shortname.StartsWith("seed.", StringComparison.Ordinal) ||
             item.info.shortname.StartsWith("clone.", StringComparison.Ordinal));

        private static bool IsPlantable(Item item) => IsSeedOrCloneType(item) && item.amount > 0;

        private static string SeedKey(Item item)
        {
            if (!IsPlantable(item))
            {
                return null;
            }
            return item.info.shortname + ":" +
                   (item.instanceData == null
                       ? "none"
                       : "gene:" + item.instanceData.dataInt.ToString(CultureInfo.InvariantCulture));
        }

        private static string CropKey(GrowableEntity crop)
        {
            if (crop?.Properties?.SeedItem == null || crop.Genes == null)
            {
                return null;
            }
            return crop.Properties.SeedItem.shortname + ":gene:" +
                   GrowableGeneEncoding.EncodeGenesToInt(crop.Genes).ToString(CultureInfo.InvariantCulture);
        }

        private static int HarvestCount(GrowableEntity crop) =>
            ReferenceEquals(crop, null) ? -1 : (int)HarvestCounter.GetValue(crop);

        private static bool CanUse(BasePlayer player, PlanterBox planter)
        {
            if (player == null || planter == null || planter.IsDestroyed || planter.OwnerID == 0 || !player.CanBuild())
            {
                return false;
            }
            if (planter.OwnerID == player.userID)
            {
                return true;
            }
            RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance.FindTeam(player.currentTeam);
            return team != null && team.members.Contains(planter.OwnerID);
        }

        private static bool CanUseOwnedFloor(BasePlayer player, PlanterBox planter)
        {
            if (player == null || planter == null || planter.IsDestroyed || planter.OwnerID == 0 ||
                planter is PlanterBoxStatic || planter.PlantPot)
            {
                return false;
            }
            if (planter.OwnerID == player.userID)
            {
                return true;
            }
            RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance.FindTeam(player.currentTeam);
            return team != null && team.members.Contains(planter.OwnerID);
        }

        private static bool TryRootAccess(BasePlayer player, PlanterBox planter, out BuildingPrivlidge cupboard)
        {
            cupboard = null;
            if (!CanUse(player, planter) || planter is PlanterBoxStatic || planter.PlantPot)
            {
                return false;
            }
            cupboard = planter.GetBuildingPrivilege();
            return cupboard == null || cupboard.IsAuthed(player);
        }

        private static bool ValidRootAccess(Trigger trigger)
        {
            BuildingPrivlidge cupboard = trigger.RootCupboard;
            return CanUseOwnedFloor(trigger.Player, trigger.Root) &&
                   (ReferenceEquals(cupboard, null) || (cupboard != null && !cupboard.IsDestroyed && cupboard.IsAuthed(trigger.Player)));
        }

        private static bool InReach(BasePlayer player, BaseEntity entity, float radius) =>
            entity != null && !entity.IsDestroyed &&
            Vector3.Distance(player.eyes.position, entity.transform.position) <= radius &&
            entity.IsVisible(player.eyes.position, radius);

        private static bool InReach(BasePlayer player, BaseEntity entity, Vector3 position, float radius) =>
            Vector3.Distance(player.eyes.position, position) <= radius &&
            entity.IsVisible(player.eyes.position, position, radius);

        private bool CanCollectSafely(BasePlayer player)
        {
            ItemContainer main = player.inventory.containerMain;
            return main != null && main.capacity - main.itemList.Count >= settings.FreeMainSlotsForCollect;
        }

        private static int ContainerAmount(ItemContainer container)
        {
            if (container?.itemList == null)
            {
                return 0;
            }

            int sum = 0;
            for (int i = 0; i < container.itemList.Count; i++)
            {
                sum += container.itemList[i].amount;
            }
            return sum;
        }

        private static int MainBeltAmount(BasePlayer player) =>
            ContainerAmount(player.inventory.containerMain) + ContainerAmount(player.inventory.containerBelt);

        private static int CarriedAmount(BasePlayer player)
        {
            Item backpack = player.inventory.GetBackpackWithInventory();
            return MainBeltAmount(player) + ContainerAmount(backpack?.contents);
        }

        private static Item FindMatchingItem(ItemContainer container, string seedKey)
        {
            if (container?.itemList == null)
            {
                return null;
            }

            for (int i = 0; i < container.itemList.Count; i++)
            {
                Item item = container.itemList[i];
                if (IsPlantable(item) && SeedKey(item) == seedKey)
                {
                    return item;
                }
            }
            return null;
        }

        private static Item FindCarriedSeed(BasePlayer player, string seedKey)
        {
            Item found = FindMatchingItem(player.inventory.containerBelt, seedKey)
                ?? FindMatchingItem(player.inventory.containerMain, seedKey);
            if (found != null)
            {
                return found;
            }

            Item backpack = player.inventory.GetBackpackWithInventory();
            return FindMatchingItem(backpack?.contents, seedKey);
        }

        private static int CountEmptySockets(PlanterBox planter)
        {
            Socket_Base[] sockets = PrefabAttribute.server.FindAll<Socket_Base>(planter.prefabID);
            if (sockets == null)
            {
                return 0;
            }

            int count = 0;
            for (int i = 0; i < sockets.Length; i++)
            {
                Socket_Base socket = sockets[i];
                if (socket != null && socket.female && !planter.IsOccupied(socket))
                {
                    count++;
                }
            }
            return count;
        }

        private string DescribeNearby(BasePlayer player, Session session)
        {
            var parts = new List<string>(2);
            if (session.Collect == CollectMode.Harvest) parts.Add(Text(player, "Harvest"));
            if (session.Collect == CollectMode.Clone) parts.Add(Text(player, "Clone"));
            if (session.Plant) parts.Add(Text(player, "Plant"));
            return string.Join(" + ", parts.ToArray());
        }

        private string DescribeFloor(BasePlayer player, LinkAction actions)
        {
            var parts = new List<string>(3);
            if ((actions & LinkAction.Harvest) != 0) parts.Add(Text(player, "Harvest"));
            if ((actions & LinkAction.Clone) != 0) parts.Add(Text(player, "Clone"));
            if ((actions & LinkAction.Plant) != 0) parts.Add(Text(player, "Plant"));
            return string.Join(" + ", parts.ToArray());
        }

        private string Text(BasePlayer player, string key)
        {
            string code = lang.GetLanguage(player.UserIDString) ?? "en";
            return lang.GetMessageByLanguage(key, this,
                code.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : code);
        }

        private void Say(BasePlayer player, string key, params object[] values)
        {
            if (player == null || !player.IsConnected)
            {
                return;
            }

            string template = Text(player, key);
            player.ChatMessage(values == null || values.Length == 0
                ? template
                : string.Format(CultureInfo.InvariantCulture, template, values));
        }

        private void SayBatchSummary(BasePlayer player, Batch batch, string reasonKey)
        {
            int[] counts = { batch.Harvested, batch.Cloned, batch.Cleared, batch.Planted, batch.Skipped, batch.Remaining };
            var parts = new List<string>(8);
            for (int i = 0; i < SummaryCountKeys.Length; i++)
            {
                if (counts[i] > 0)
                {
                    parts.Add(string.Format(CultureInfo.InvariantCulture, Text(player, SummaryCountKeys[i]), counts[i]));
                }
            }

            if (batch.Dropped > 0)
            {
                parts.Add(string.Format(CultureInfo.InvariantCulture, Text(player, "SummaryDropped"), batch.Dropped));
            }

            string reasonText = Text(player, reasonKey);
            if (reasonText != Text(player, "BatchDone"))
            {
                parts.Add(reasonText);
            }

            if (parts.Count == 0)
            {
                player.ChatMessage(Text(player, "SummaryEmpty"));
                return;
            }

            string language = lang.GetLanguage(player.UserIDString) ?? "en";
            bool chinese = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            player.ChatMessage(string.Join(chinese ? "；" : "; ", parts.ToArray()) + (chinese ? "。" : "."));
        }

        #endregion
    }
}
