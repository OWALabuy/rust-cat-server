using System;
using System.Collections.Generic;
using HarmonyLib;
using System.Globalization;
using System.Linq;
using Oxide.Core;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("TcBatchUpgrade", "OWALabuy", "0.5.2")]
    [Description("Upgrade owned or native-team building blocks with resources from their tool cupboard.")]
    public class TcBatchUpgrade : RustPlugin
    {
        private const string UsePermission = "tcbatchupgrade.use";
        private const string Panel = "TcBatchUpgrade.Panel";
        private const ulong ShippingContainerSkin = 10221;
        private const int RandomContainerColour = 0;
        private const int NoContainerColour = -1;
        private static readonly string[] ColourNamesEn = { "Light blue", "Light green", "Purple", "Dark red", "Orange", "White", "Black", "Brown", "Dark blue", "Dark green", "Red", "Beige", "Yellow", "Dark grey", "Teal", "Light grey" };
        private static readonly string[] ColourNamesZh = { "浅蓝", "浅绿", "紫色", "暗红", "橙色", "白色", "黑色", "棕色", "深蓝", "深绿", "红色", "米色", "黄色", "深灰", "蓝绿", "浅灰" };
        private static readonly string[] ColourSwatches = { "0.376 0.557 0.749 1", "0.455 0.718 0.353 1", "0.573 0.290 0.831 1", "0.420 0.173 0.114 1", "0.820 0.455 0.141 1", "0.867 0.867 0.867 1", "0.204 0.188 0.176 1", "0.400 0.329 0.275 1", "0.196 0.224 0.333 1", "0.243 0.345 0.200 1", "0.729 0.294 0.188 1", "0.780 0.529 0.392 1", "0.843 0.663 0.224 1", "0.341 0.325 0.314 1", "0.212 0.341 0.376 1", "0.663 0.608 0.565 1" };
        private readonly Dictionary<ulong, BuildingPrivlidge> openCupboards = new Dictionary<ulong, BuildingPrivlidge>();
        private readonly Dictionary<ulong, Selection> selections = new Dictionary<ulong, Selection>();
        private readonly Dictionary<ulong, int> selectedGrades = new Dictionary<ulong, int>();
        private readonly Dictionary<ulong, string> notices = new Dictionary<ulong, string>();
        private readonly HashSet<ulong> collapsedPanels = new HashSet<ulong>();
        private readonly Dictionary<uint, Job> jobs = new Dictionary<uint, Job>();
        private Settings settings;
        private int batchFrame = -1, blocksThisFrame, preparationsThisFrame;
        private readonly System.Diagnostics.Stopwatch batchClock = new System.Diagnostics.Stopwatch();

        private class Settings
        {
            public int MaxBlocksPerBuilding = 500;
            public int BlocksPerBatch = 10;
            public float BatchDelaySeconds = 0.1f;
            public float MaxDistanceFromCupboard = 5f;
            public bool AllowNativeTeamBlocks = true;
            public Dictionary<int, List<SkinOption>> Skins = new Dictionary<int, List<SkinOption>>
            {
                [1] = new List<SkinOption> { new SkinOption { Name = "Legacy Wood", NameZh = "古代木刻", Id = 10232 } },
                [2] = new List<SkinOption>
                {
                    new SkinOption { Name = "Adobe", NameZh = "土坯", Id = 10220 },
                    new SkinOption { Name = "Brick", NameZh = "砖墙", Id = 10223 },
                    new SkinOption { Name = "Brutalist", NameZh = "粗野主义", Id = 10225 },
                    new SkinOption { Name = "Jungle", NameZh = "丛林", Id = 10326 },
                    new SkinOption { Name = "Crypt", NameZh = "墓穴", Id = 10472 }
                },
                [3] = new List<SkinOption> { new SkinOption { Name = "Shipping Container", NameZh = "集装箱", Id = 10221 } },
                [4] = new List<SkinOption> { new SkinOption { Name = "Space Station", NameZh = "空间站", Id = 10430 } }
            };
        }

        private class SkinOption
        {
            public string Name;
            public string NameZh;
            public ulong Id;
        }

        private class Selection
        {
            public BuildingGrade.Enum Target;
            public ulong Skin;
            public int Colour = NoContainerColour;
        }

        private class Job
        {
            public Preparation Context;
            public BasePlayer Player;
            public BuildingPrivlidge Cupboard;
            public BuildingManager.Building Building;
            public BuildingGrade.Enum Target;
            public ulong Skin;
            public int Colour;
            public bool ReskinOnly;
            public bool RepairOnly;
            public Queue<BuildingBlock> Blocks;
            public int Upgraded;
            public int Skipped;
            public int MissingMaterials;
            public int RecentlyDamaged;
            public Dictionary<int, int> Spent = new Dictionary<int, int>();
        }

        protected override void LoadDefaultConfig()
        {
            settings = new Settings();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            settings = Config.ReadObject<Settings>() ?? new Settings();
            if (settings.MaxBlocksPerBuilding < 1 || settings.MaxBlocksPerBuilding > 5000 ||
                settings.BlocksPerBatch < 1 || settings.BlocksPerBatch > 50 ||
                settings.BatchDelaySeconds < 0.05f || settings.BatchDelaySeconds > 5f ||
                float.IsNaN(settings.BatchDelaySeconds) ||
                settings.MaxDistanceFromCupboard < 1f || settings.MaxDistanceFromCupboard > 20f ||
                float.IsNaN(settings.MaxDistanceFromCupboard))
                throw new Exception("Invalid TcBatchUpgrade settings");
            if (settings.Skins == null || settings.Skins.Any(p => p.Key < 1 || p.Key > 4 ||
                p.Value == null || p.Value.Count > 7 || p.Value.Any(s => s == null ||
                string.IsNullOrWhiteSpace(s.Name) || s.Name.Length > 30 ||
                (s.NameZh != null && s.NameZh.Length > 30) || s.Id == 0 || s.Id > int.MaxValue)))
                throw new Exception("Invalid TcBatchUpgrade skins");
        }

        protected override void SaveConfig() => Config.WriteObject(settings, true);

        private void Init()
        {
            permission.RegisterPermission(UsePermission, this);
            preparationInstance = this;
            runtimeSlot = AppDomain.CurrentDomain.GetData(PreparationPatchId) as long[];
            if (runtimeSlot == null) AppDomain.CurrentDomain.SetData(PreparationPatchId, runtimeSlot = new long[1]);
            runtimeTicket = runtimeSlot[0] = unchecked(runtimeSlot[0] + 1);
            try
            {
                preparationHarmony = new Harmony(PreparationPatchId);
                preparationHarmony.UnpatchAll(PreparationPatchId);
                foreach (string method in new[] { "AddDecayEntity", "RemoveDecayEntity" })
                {
                    var native = AccessTools.Method(typeof(BuildingManager.Building), method, new[] { typeof(DecayEntity) });
                    if (native == null) throw new MissingMethodException(method);
                    preparationHarmony.Patch(native, postfix: new HarmonyMethod(typeof(TcBatchUpgrade), nameof(BuildingChanged)));
                }
                foreach (var native in new[] {
                    AccessTools.PropertySetter(typeof(BaseCombatEntity), "health"),
                    AccessTools.Method(typeof(BuildingBlock), "SetGrade", new[] { typeof(BuildingGrade.Enum) }),
                    AccessTools.Method(typeof(BuildingBlock), "ChangeGradeAndSkin"),
                    AccessTools.Method(typeof(BuildingBlock), "SetCustomColour", new[] { typeof(uint) }) })
                {
                    if (native == null) throw new MissingMethodException("Building state API");
                    preparationHarmony.Patch(native, postfix: new HarmonyMethod(typeof(TcBatchUpgrade), nameof(BlockChanged)));
                }
                preparationReady = true;
            }
            catch (Exception error) { PrintError("Building preparation unavailable: " + error); }
        }

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Title"] = "TC Base Upgrade · Cupboard Materials",
                ["MaintenanceTitle"] = "TC Building Maintenance",
                ["ChooseAction"] = "Repair damaged blocks directly, or select a grade and skin to upgrade.",
                ["RepairButton"] = "Repair base · TC materials", ["RepairQuoteButton"] = "Repair cost",
                ["RepairPreview"] = "Repair {0} blocks · Cost: {1}\n{2} recently damaged blocks must wait for the repair cooldown.",
                ["RepairDone"] = "Repair: {0} fixed, {1} lacked materials, {2} cooling down, {3} skipped.\nSpent: {4}. {5}",
                ["NoRepairBlocks"] = "No damaged building blocks within your repair permissions.",
                ["Collapse"] = "Hide ▲", ["Expand"] = "Bulk upgrade ▼",
                ["Wood"] = "Wood", ["Stone"] = "Stone", ["Metal"] = "Metal", ["Armored"] = "Armored",
                ["Vanilla"] = "Default", ["Locked"] = "Not owned",
                ["ContainerColour"] = "Container colour", ["RandomColour"] = "Random per block",
                ["ChooseGrade"] = "Choose a grade, then choose a skin (or Default).",
                ["ChooseSkin"] = "Grade selected. Choose a skin or Default before starting.",
                ["ChooseFirst"] = "Choose a grade and skin in this TC first.",
                ["UpgradeButton"] = "Upgrade with TC materials", ["ReskinButton"] = "Reskin current grade",
                ["Preview"] = "Upgrade {0} blocks · Full cost: {1}\nReskin {2} blocks · Click an action below.",
                ["PreparationExpired"] = "The building check timed out. Try again.", ["Preparing"] = "Checking building…", ["PreparationBusy"] = "Too many building operations. Try again shortly.",
                ["BuildingChanged"] = "The building changed. Try again.", ["BuildingTooLarge"] = "This building is too large for a batch operation.",
                ["NoCost"] = "none", ["TooMany"] = "Eligible blocks exceed the limit of {1}.",
                ["NotOwned"] = "You do not own this building skin.",
                ["NoAccess"] = "Open an authorized tool cupboard first.",
                ["Busy"] = "This building already has a batch operation running.",
                ["SkinUnavailable"] = "This skin is currently unavailable.",
                ["NoBlocks"] = "No eligible blocks, or the per-job block limit was exceeded.",
                ["Cancelled"] = "Operation interrupted", ["AccessChanged"] = "Access or cupboard changed",
                ["Error"] = "An error occurred; operation stopped",
                ["UpgradeDone"] = "Upgrade finished: {0} changed, {1} lacked materials, {2} skipped. {3}",
                ["ReskinDone"] = "Reskin finished: {0} changed, {1} lacked materials, {2} skipped. {3}",
                ["WoodItem"] = "Wood", ["StoneItem"] = "Stones", ["MetalItem"] = "Metal Fragments", ["HqmItem"] = "High Quality Metal"
            }, this, "en");
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["Title"] = "TC 建筑批量升级 · 使用柜内材料",
                ["MaintenanceTitle"] = "TC 建筑维护",
                ["ChooseAction"] = "可直接一键修家；升级请先选择等级和皮肤。",
                ["RepairButton"] = "一键修家 · 使用 TC 材料", ["RepairQuoteButton"] = "修理估价",
                ["RepairPreview"] = "可修理 {0} 块 · 需要 {1}\n另有 {2} 块刚受击，需等待原生修理冷却。",
                ["RepairDone"] = "修理结束：修好 {0} 块，缺材料 {1} 块，受击冷却 {2} 块，跳过 {3} 块。\n消耗：{4}。{5}",
                ["NoRepairBlocks"] = "没有权限范围内的受损建筑块可修理。",
                ["Collapse"] = "收起 ▲", ["Expand"] = "批量升级 ▼",
                ["Wood"] = "木", ["Stone"] = "石", ["Metal"] = "金属", ["Armored"] = "装甲",
                ["Vanilla"] = "原版", ["Locked"] = "未拥有",
                ["ContainerColour"] = "集装箱颜色", ["RandomColour"] = "逐块随机",
                ["ChooseGrade"] = "先选择建筑等级，再选择皮肤（可选原版）。",
                ["ChooseSkin"] = "已选等级。请再选皮肤或原版，然后开始操作。",
                ["ChooseFirst"] = "请先在当前 TC 面板选择等级和皮肤。",
                ["UpgradeButton"] = "用 TC 材料升级", ["ReskinButton"] = "只换当前等级的皮肤",
                ["Preview"] = "可升级 {0} 块 · 全部需要 {1}\n可换肤 {2} 块 · 点击下方按钮执行。",
                ["PreparationExpired"] = "检查超时，请重试。", ["Preparing"] = "正在检查建筑…", ["PreparationBusy"] = "建筑任务较多，请稍后重试。",
                ["BuildingChanged"] = "建筑发生变化，请重试。", ["BuildingTooLarge"] = "这栋建筑过大，无法批量处理。",
                ["NoCost"] = "无", ["TooMany"] = "可处理块数超过上限 {1}。",
                ["NotOwned"] = "你还没有拥有这个建筑皮肤。",
                ["NoAccess"] = "请先打开已授权的工具柜。",
                ["Busy"] = "这栋建筑已有批量任务在运行。",
                ["SkinUnavailable"] = "该皮肤当前不可用。",
                ["NoBlocks"] = "没有符合条件的建筑块，或超过单次处理上限。",
                ["Cancelled"] = "操作中断", ["AccessChanged"] = "权限或工具柜状态变化",
                ["Error"] = "发生错误，操作已停止",
                ["UpgradeDone"] = "升级结束：成功 {0} 块，材料不足 {1} 块，跳过 {2} 块。{3}",
                ["ReskinDone"] = "换肤结束：成功 {0} 块，材料不足 {1} 块，跳过 {2} 块。{3}",
                ["WoodItem"] = "木头", ["StoneItem"] = "石头", ["MetalItem"] = "金属碎片", ["HqmItem"] = "高级金属"
            }, this, "zh-CN");
        }

        private string Message(string key, BasePlayer player, params object[] args)
        {
            var format = lang.GetMessage(key, this, player.UserIDString);
            return args.Length == 0 ? format : string.Format(format, args);
        }

        private bool IsChinese(BasePlayer player) => lang.GetLanguage(player.UserIDString)?.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true;

        private string SkinName(BasePlayer player, SkinOption option) =>
            IsChinese(player) && !string.IsNullOrEmpty(option.NameZh) ? option.NameZh : option.Name;

        private static bool IsContainerColour(BuildingGrade.Enum grade, ulong skin) =>
            grade == BuildingGrade.Enum.Metal && skin == ShippingContainerSkin;

        private static bool ValidColour(BuildingGrade.Enum grade, ulong skin, int colour) =>
            IsContainerColour(grade, skin) ? colour >= RandomContainerColour && colour <= ColourSwatches.Length : colour == NoContainerColour;

        private string ColourName(BasePlayer player, int colour) =>
            colour == RandomContainerColour ? Message("RandomColour", player) :
            (IsChinese(player) ? ColourNamesZh : ColourNamesEn)[colour - 1];

        private string ResourceName(BasePlayer player, ItemDefinition definition)
        {
            if (definition == null) return "?";
            switch (definition.shortname)
            {
                case "wood": return Message("WoodItem", player);
                case "stones": return Message("StoneItem", player);
                case "metal.fragments": return Message("MetalItem", player);
                case "metal.refined": return Message("HqmItem", player);
                default: return definition.displayName.english;
            }
        }

        private void Unload()
        {
            bool currentRuntime = runtimeSlot != null && runtimeSlot[0] == runtimeTicket;
            stopping = true; preparationTicket++;
            while (preparationQueue.Count > 0) ReleasePreparation(preparationQueue.First.Value);
            preparations.Clear(); preparingBuildings.Clear();
            if (ReferenceEquals(preparationInstance, this))
            {
                preparationInstance = null;
                if (currentRuntime) { runtimeSlot[0]++; preparationHarmony?.UnpatchAll(PreparationPatchId); }
            }
            jobs.Clear();
            if (currentRuntime)
                foreach (var player in BasePlayer.activePlayerList) CuiHelper.DestroyUi(player, Panel);
            openCupboards.Clear(); cupboardPlayers.Clear();
            selections.Clear();
            selectedGrades.Clear();
            notices.Clear();
            collapsedPanels.Clear();
        }

        private bool HasAccess(BasePlayer player, BuildingPrivlidge tc, bool requireLoot)
        {
            if (!PreparationRuntimeCurrent() || player == null || !player.IsConnected || tc == null || tc.IsDestroyed ||
                !permission.UserHasPermission(player.UserIDString, UsePermission) ||
                !tc.IsAuthed(player) || !player.CanBuild() ||
                Vector3.Distance(player.transform.position, tc.transform.position) > settings.MaxDistanceFromCupboard)
                return false;
            if (!requireLoot) return true;
            return cupboardPlayers.TryGetValue(player.userID, out var body) && ReferenceEquals(body, player) &&
                   openCupboards.TryGetValue(player.userID, out var open) && ReferenceEquals(open, tc) &&
                   ReferenceEquals(player.inventory?.loot?.entitySource, tc);
        }

        private void OnLootEntity(BasePlayer player, BaseEntity entity)
        {
            var tc = entity as BuildingPrivlidge;
            if (tc == null || !HasAccess(player, tc, false)) return;
            CancelPlayerJobs(player);
            cupboardPlayers[player.userID] = player;
            openCupboards[player.userID] = tc;
            collapsedPanels.Remove(player.userID);
            timer.Once(0.1f, () =>
            {
                if (HasAccess(player, tc, true)) ShowUi(player, tc);
            });
        }

        private void OnPlayerLootEnd(PlayerLoot loot)
        {
            var player = loot?.GetComponent<BasePlayer>();
            if (player == null || !cupboardPlayers.TryGetValue(player.userID, out var body) || !ReferenceEquals(body, player)) return;
            cupboardPlayers.Remove(player.userID);
            openCupboards.Remove(player.userID);
            selections.Remove(player.userID);
            selectedGrades.Remove(player.userID);
            notices.Remove(player.userID);
            collapsedPanels.Remove(player.userID);
            CuiHelper.DestroyUi(player, Panel);
            CancelPlayerJobs(player);
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null || !cupboardPlayers.TryGetValue(player.userID, out var body) || !ReferenceEquals(body, player)) return;
            cupboardPlayers.Remove(player.userID);
            openCupboards.Remove(player.userID);
            selections.Remove(player.userID);
            selectedGrades.Remove(player.userID);
            notices.Remove(player.userID);
            collapsedPanels.Remove(player.userID);
            CancelPlayerJobs(player);
        }

        private void CancelPlayerJobs(BasePlayer player)
        {
            if (preparations.TryGetValue(player.userID, out var pending) && ReferenceEquals(pending.Job.Player, player))
                ReleasePreparation(pending);
            // Active jobs are capped at PreparationLimit; this cancellation cannot walk building history.
            foreach (var job in jobs.Values.Where(j => ReferenceEquals(j.Player, player)).ToList())
                Finish(job, "Cancelled");
        }

        private bool TryGetBuilding(BuildingPrivlidge tc, out BuildingManager.Building building)
        {
            building = tc.GetBuilding();
            return building != null && ReferenceEquals(building.GetDominatingBuildingPrivilege(), tc) &&
                   building.decayEntities != null;
        }

        private bool OwnsBlock(BasePlayer player, BuildingBlock block)
        {
            if (block.OwnerID == player.userID) return true;
            if (!settings.AllowNativeTeamBlocks || block.OwnerID == 0) return false;
            var team = RelationshipManager.ServerInstance.FindTeam(player.currentTeam);
            return team != null && team.members.Contains(block.OwnerID);
        }

        private bool Eligible(BasePlayer player, BuildingPrivlidge tc, BuildingManager.Building building,
            BuildingBlock block, BuildingGrade.Enum target, ulong skin, int colour, bool reskinOnly)
        {
            if (block == null || block.IsDestroyed || block.blockDefinition == null ||
                block.GetBuilding() != building ||
                (reskinOnly ? block.grade != target ||
                    (block.skinID == skin && (colour == NoContainerColour ||
                        (colour != RandomContainerColour && block.customColour == (uint)colour))) :
                    block.grade >= target) ||
                !OwnsBlock(player, block) || !SupportsSkin(block, target, skin) ||
                !ReferenceEquals(block.GetBuildingPrivilege(), tc))
                return false;
            return true;
        }

        private static bool SupportsSkin(BuildingBlock block, BuildingGrade.Enum target, ulong skin)
        {
            var grade = block.blockDefinition.GetGrade(target, skin);
            return grade != null && grade.gradeBase.type == target && grade.gradeBase.skin == skin;
        }

        private bool AllowedSkin(BasePlayer player, BuildingGrade.Enum grade, ulong skin)
        {
            if (skin == 0) return true;
            if (!settings.Skins.TryGetValue((int)grade, out var options) || !options.Any(s => s.Id == skin))
                return false;
            // Rust expects the building skin's content ID, not a workshop item ID.
            return player.blueprints != null && player.blueprints.CheckSkinOwnership((int)skin, player);
        }

        // BEGIN TC PREPARATION
        // One plugin-wide slice covers discovery, ordering, quote calculation and execution.
        // 65,536 native decay entries is an explicit admission bound (including non-blocks),
        // not an eligible-block estimate. Oversized buildings stop before enumerating anything.
        private const int PreparationLimit = 64, CandidateLimit = 65536;
        private const string PreparationPatchId = "owalabuy.tcbatchupgrade.preparation";
        private static TcBatchUpgrade preparationInstance;
        private Harmony preparationHarmony;
        private bool stopping, preparationReady;
        private long preparationTicket, runtimeTicket;
        private long[] runtimeSlot;
        private readonly LinkedList<Preparation> preparationQueue = new LinkedList<Preparation>();
        private readonly Dictionary<ulong, Preparation> preparations = new Dictionary<ulong, Preparation>();
        private readonly Dictionary<uint, Preparation> preparingBuildings = new Dictionary<uint, Preparation>();
        private readonly Dictionary<BuildingManager.Building, BuildingRevision> preparationRevisions = new Dictionary<BuildingManager.Building, BuildingRevision>();
        private readonly Dictionary<ulong, BasePlayer> cupboardPlayers = new Dictionary<ulong, BasePlayer>();
        private bool preparationScheduled;
        private int preparationFrame = -1;
        private sealed class BuildingRevision { public int Readers; public long Value; }
        private sealed class Candidate
        {
            public BuildingBlock Block; public float X, Z; public int Ordinal;
        }
        private sealed class CandidateOrder : IComparer<Candidate>
        {
            public int Compare(Candidate a, Candidate b)
            {
                int n = a.X.CompareTo(b.X); if (n == 0) n = a.Z.CompareTo(b.Z);
                return n == 0 ? a.Ordinal.CompareTo(b.Ordinal) : n;
            }
        }
        private sealed class Preparation
        {
            public Job Job; public Selection Choice; public bool Preview, Quote, Cancelled;
            public long Birth, Version; public uint Seed, Size; public string Wipe;
            public BuildingRevision Revision; public object Membership; public IEnumerator<DecayEntity> Scan;
            public LinkedListNode<Preparation> Node;
            public int Count, Reskins, Ready, Cooling, Retries, Scanned, Phase, FenceFrame;
            public double Deadline;
            public SortedSet<Candidate> Ordered = new SortedSet<Candidate>(new CandidateOrder());
            public Dictionary<int, int> Total = new Dictionary<int, int>();
        }
        private static void BuildingChanged(BuildingManager.Building __instance)
        {
            var p = preparationInstance;
            if (p != null && !p.stopping && __instance != null && p.preparationRevisions.TryGetValue(__instance, out var revision))
                revision.Value++;
        }
        private static void BlockChanged(BaseCombatEntity __instance)
        {
            // Most native health writes are unrelated to a building under preparation.
            if (preparationInstance == null || preparationInstance.preparationRevisions.Count == 0) return;
            var block = __instance as BuildingBlock;
            if (block != null) BuildingChanged(block.GetBuilding());
        }
        private bool PreparationRuntimeCurrent() => !stopping && ReferenceEquals(preparationInstance, this) && runtimeSlot != null && runtimeSlot[0] == runtimeTicket;
        private bool PreparationWorldCurrent(Preparation work) => PreparationRuntimeCurrent() &&
            work.Birth == SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks && work.Seed == World.Seed &&
            work.Size == World.Size && work.Wipe == SaveRestore.WipeId;
        private bool PreparationCurrent(Preparation work, bool checkDeadline = true)
        {
            var job = work.Job;
            return !work.Cancelled && PreparationWorldCurrent(work) && (!checkDeadline || Time.realtimeSinceStartupAsDouble <= work.Deadline) &&
                preparations.TryGetValue(job.Player.userID, out var current) && ReferenceEquals(current, work) &&
                cupboardPlayers.TryGetValue(job.Player.userID, out var body) && ReferenceEquals(body, job.Player) &&
                // Dominance walks the building's TC set; membership revisions fence the cached verdict.
                // Recheck dominance only at admission, restart and final handoff, never per candidate.
                HasAccess(job.Player, job.Cupboard, true) && ReferenceEquals(job.Cupboard.GetBuilding(), job.Building) &&
                ReferenceEquals(job.Building.decayEntities, work.Membership) &&
                (job.RepairOnly || selections.TryGetValue(job.Player.userID, out var choice) && ReferenceEquals(choice, work.Choice) &&
                    AllowedSkin(job.Player, job.Target, job.Skin) && ValidColour(job.Target, job.Skin, job.Colour));
        }
        private void QueuePreparation(Job job, Selection choice, bool preview, bool quote)
        {
            if (!preparationReady || stopping) { ShowNotice(job.Player, job.Cupboard, "Error"); return; }
            if (jobs.ContainsKey(job.Building.ID) || preparingBuildings.TryGetValue(job.Building.ID, out var locked) &&
                (!preparations.TryGetValue(job.Player.userID, out var own) || !ReferenceEquals(locked, own)))
            { ShowNotice(job.Player, job.Cupboard, "Busy"); return; }
            if (preparations.TryGetValue(job.Player.userID, out var old)) ReleasePreparation(old);
            if (preparations.Count >= PreparationLimit || !preview && jobs.Count + preparingBuildings.Count >= PreparationLimit)
            { ShowNotice(job.Player, job.Cupboard, "PreparationBusy"); return; }
            if (job.Building.decayEntities.Count > CandidateLimit)
            { ShowNotice(job.Player, job.Cupboard, "BuildingTooLarge"); return; }
            var scan = job.Building.decayEntities.GetEnumerator();
            if (!preparationRevisions.TryGetValue(job.Building, out var revision))
                preparationRevisions.Add(job.Building, revision = new BuildingRevision());
            var work = new Preparation { Job = job, Choice = choice, Preview = preview, Quote = quote,
                Revision = revision, Membership = job.Building.decayEntities, Version = revision.Value, Birth = SaveRestore.SaveCreatedTime.ToUniversalTime().Ticks,
                Seed = World.Seed, Size = World.Size, Wipe = SaveRestore.WipeId,
                Deadline = Time.realtimeSinceStartupAsDouble + 120 };
            work.Scan = scan;
            revision.Readers++;
            job.Blocks = new Queue<BuildingBlock>(); job.Context = work;
            preparations[job.Player.userID] = work;
            if (!preview) preparingBuildings[job.Building.ID] = work;
            work.Node = preparationQueue.AddLast(work);
            try { ShowNotice(job.Player, job.Cupboard, "Preparing"); }
            catch (Exception error) { FailPreparation(work, error); }
            SchedulePreparation();
        }
        private void ReleasePreparation(Preparation work)
        {
            if (work.Cancelled) return;
            work.Cancelled = true;
            var scan = work.Scan; work.Scan = null;
            try { scan?.Dispose(); } catch (Exception error) { try { PrintError("Building scan disposal failed: " + error); } catch { } }
            if (work.Node != null) preparationQueue.Remove(work.Node); work.Node = null;
            if (preparations.TryGetValue(work.Job.Player.userID, out var same) && ReferenceEquals(same, work)) preparations.Remove(work.Job.Player.userID);
            if (preparingBuildings.TryGetValue(work.Job.Building.ID, out same) && ReferenceEquals(same, work)) preparingBuildings.Remove(work.Job.Building.ID);
            if (--work.Revision.Readers == 0) preparationRevisions.Remove(work.Job.Building);
        }
        private void PreparationNotice(Preparation work, string key, params object[] args)
        {
            ReleasePreparation(work);
            // UI/permission integrations can throw or re-enter. Locks are already released.
            try
            {
                if (PreparationWorldCurrent(work) && cupboardPlayers.TryGetValue(work.Job.Player.userID, out var body) &&
                    ReferenceEquals(body, work.Job.Player)) ShowNotice(work.Job.Player, work.Job.Cupboard, key, args);
            }
            catch (Exception error) { try { PrintError("Building result could not be shown: " + error); } catch { } }
        }
        private void FailPreparation(Preparation work, Exception error)
        {
            ReleasePreparation(work);
            if (jobs.TryGetValue(work.Job.Building.ID, out var active) && ReferenceEquals(active, work.Job))
            { try { Finish(work.Job, "Error"); } catch { } }
            try { PrintError("Building preparation stopped: " + error); } catch { }
            PreparationNotice(work, "Error");
        }
        private void SchedulePreparation()
        {
            if (preparationScheduled || stopping || preparationQueue.Count == 0) return;
            preparationScheduled = true; long ticket = ++preparationTicket;
            timer.Once(0.01f, () =>
            {
                if (stopping || ticket != preparationTicket || !ReferenceEquals(preparationInstance, this)) return;
                preparationScheduled = false; ContinuePreparation();
            });
        }
        private bool TrySpendPreparationBudget()
        {
            if (batchFrame != Time.frameCount)
            { batchFrame = Time.frameCount; blocksThisFrame = 0; preparationsThisFrame = 0; batchClock.Restart(); }
            if (preparationsThisFrame >= 128 || (blocksThisFrame > 0 || preparationsThisFrame > 0) && batchClock.Elapsed.TotalMilliseconds >= 2) return false;
            preparationsThisFrame++; return true;
        }
        private void AddPreparationCost(Preparation work, Dictionary<int, int> cost)
        {
            if (cost == null) return;
            foreach (var pair in cost)
                work.Total[pair.Key] = work.Total.TryGetValue(pair.Key, out var old) ? checked(old + pair.Value) : pair.Value;
        }
        private bool RestartPreparation(Preparation work)
        {
            if (++work.Retries > 3 || work.Job.Building.decayEntities.Count > CandidateLimit ||
                !TryGetBuilding(work.Job.Cupboard, out var building) || !ReferenceEquals(building, work.Job.Building)) return false;
            work.Scan?.Dispose(); work.Scan = work.Job.Building.decayEntities.GetEnumerator();
            work.Version = work.Revision.Value;
            work.Ordered = new SortedSet<Candidate>(new CandidateOrder()); work.Total = new Dictionary<int, int>();
            work.Job.Blocks = new Queue<BuildingBlock>();
            work.Count = work.Reskins = work.Ready = work.Cooling = work.Scanned = work.Phase = 0;
            return true;
        }
        private void ContinuePreparation()
        {
            if (stopping || !ReferenceEquals(preparationInstance, this) || preparationFrame == Time.frameCount)
            { SchedulePreparation(); return; }
            preparationFrame = Time.frameCount;
            while (preparationQueue.Count > 0 && TrySpendPreparationBudget())
            {
                var work = preparationQueue.First.Value;
                preparationQueue.RemoveFirst(); work.Node = preparationQueue.AddLast(work);
                try
                {
                    if (!PreparationCurrent(work))
                    {
                        if (Time.realtimeSinceStartupAsDouble > work.Deadline && PreparationCurrent(work, false))
                            PreparationNotice(work, "PreparationExpired");
                        else ReleasePreparation(work);
                        continue;
                    }
                    if (work.Version != work.Revision.Value)
                    {
                        if (!RestartPreparation(work)) PreparationNotice(work, "BuildingChanged");
                        continue;
                    }
                    if (work.Phase == 0)
                    {
                        bool more;
                        try { more = work.Scan.MoveNext(); }
                        catch (InvalidOperationException)
                        {
                            if (!RestartPreparation(work)) PreparationNotice(work, "BuildingChanged");
                            continue;
                        }
                        if (!more)
                        { work.Scan.Dispose(); work.Scan = null; work.Phase = 1; work.FenceFrame = Time.frameCount; continue; }
                        if (++work.Scanned > CandidateLimit)
                        { PreparationNotice(work, "BuildingTooLarge"); continue; }
                        var block = work.Scan.Current as BuildingBlock;
                        if (block == null) continue;
                        var job = work.Job;
                        bool eligible = job.RepairOnly ? RepairEligible(job, block) :
                            Eligible(job.Player, job.Cupboard, job.Building, block, job.Target, job.Skin, job.Colour, job.ReskinOnly);
                        if (eligible)
                        {
                            if (++work.Count > settings.MaxBlocksPerBuilding)
                            { PreparationNotice(work, "TooMany", work.Count, settings.MaxBlocksPerBuilding); continue; }
                            if (!work.Preview)
                            {
                                var position = block.transform.position;
                                work.Ordered.Add(new Candidate { Block = block, X = position.x, Z = position.z, Ordinal = work.Scanned });
                            }
                            else if (work.Quote)
                            {
                                if (RepairCoolingDown(block)) work.Cooling++;
                                else { var cost = RepairCost(block); if (cost != null) { work.Ready++; AddPreparationCost(work, cost); } }
                            }
                            else AddPreparationCost(work, Cost(block, job.Target, job.Skin));
                        }
                        if (work.Preview && !job.RepairOnly && Eligible(job.Player, job.Cupboard, job.Building, block, job.Target, job.Skin, job.Colour, true)) work.Reskins++;
                    }
                    else if (work.Phase == 1)
                    {
                        // Yield a real frame before accepting the scan; membership hooks catch swap-back removals too.
                        if (work.FenceFrame == Time.frameCount) break;
                        if (work.Ordered.Count > 0)
                        { var item = work.Ordered.Min; work.Ordered.Remove(item); work.Job.Blocks.Enqueue(item.Block); }
                        else work.Phase = 2;
                    }
                    else CompletePreparation(work);
                }
                catch (Exception error) { FailPreparation(work, error); }
            }
            SchedulePreparation();
        }
        private void CompletePreparation(Preparation work)
        {
            var job = work.Job;
            if (!PreparationCurrent(work) || !TryGetBuilding(job.Cupboard, out var building) || !ReferenceEquals(building, job.Building))
            { PreparationNotice(work, "AccessChanged"); return; }
            if (work.Quote)
            {
                string price = Price(job.Player, work.Total);
                PreparationNotice(work, work.Count == 0 ? "NoRepairBlocks" : "RepairPreview", work.Ready, price, work.Cooling); return;
            }
            if (work.Preview)
            {
                string text = Message("Preview", job.Player, work.Count, Price(job.Player, work.Total), work.Reskins);
                if (IsContainerColour(job.Target, job.Skin)) text += "\n" + Message("ContainerColour", job.Player) + ": " + ColourName(job.Player, job.Colour);
                ReleasePreparation(work);
                notices[job.Player.userID] = text; ShowUi(job.Player, job.Cupboard, (int)job.Target); return;
            }
            if (job.Blocks.Count == 0) { PreparationNotice(work, job.RepairOnly ? "NoRepairBlocks" : "NoBlocks"); return; }
            ReleasePreparation(work);
            jobs[job.Building.ID] = job; Tick(job);
        }
        // END TC PREPARATION

        private bool RepairEligible(Job job, BuildingBlock block)
        {
            return block != null && !block.IsDestroyed && block.blockDefinition != null &&
                block.repair.enabled && block.GetBuilding() == job.Building &&
                ReferenceEquals(block.GetBuildingPrivilege(), job.Cupboard) && OwnsBlock(job.Player, block) &&
                block.Health() > 0f && block.Health() < block.MaxHealth() &&
                !float.IsInfinity(block.MaxHealth());
        }

        private bool RepairContextValid(Job job) => (job.Context == null || PreparationWorldCurrent(job.Context)) && HasAccess(job.Player, job.Cupboard, true) &&
            TryGetBuilding(job.Cupboard, out var building) && building == job.Building;

        private static bool RepairCoolingDown(BuildingBlock block) =>
            block.SecondsSinceAttacked <= block.GetDamageRepairCooldown();

        private static Dictionary<int, int> RepairCost(BuildingBlock block)
        {
            // Use Rust's repair recipe, grade/skin costs and native rounding, not upgrade costs.
            var ingredients = block.RepairCost((block.MaxHealth() - block.Health()) / block.MaxHealth());
            if (ingredients == null || ingredients.Count == 0) return null;
            var result = new Dictionary<int, int>();
            foreach (var ingredient in ingredients)
            {
                if (ingredient.itemDef == null || float.IsNaN(ingredient.amount) ||
                    float.IsInfinity(ingredient.amount) || ingredient.amount <= 0f || ingredient.amount > 1000000f)
                    return null;
                int amount = Mathf.CeilToInt(ingredient.amount);
                int id = ingredient.itemDef.itemid;
                result[id] = result.TryGetValue(id, out var previous) ? previous + amount : amount;
            }
            return result;
        }

        private string Price(BasePlayer player, Dictionary<int, int> cost) => cost.Count == 0 ?
            Message("NoCost", player) : string.Join(IsChinese(player) ? "、" : ", ", cost.Select(p =>
                $"{ResourceName(player, ItemManager.FindItemDefinition(p.Key))} ×{p.Value}"));

        private static Dictionary<int, int> Cost(BuildingBlock block, BuildingGrade.Enum target, ulong skin)
        {
            var result = new Dictionary<int, int>();
            foreach (var ingredient in block.blockDefinition.GetGrade(target, skin).CostToBuild())
            {
                int amount = Mathf.CeilToInt(ingredient.amount);
                if (amount > 0)
                {
                    int id = ingredient.itemDef.itemid;
                    result[id] = result.TryGetValue(id, out var previous) ? previous + amount : amount;
                }
            }
            return result;
        }

        private static bool CanPay(BuildingPrivlidge tc, Dictionary<int, int> cost)
        {
            if (tc.inventory == null) return false;
            foreach (var pair in cost)
                if (tc.inventory.itemList.Where(i => i.info.itemid == pair.Key).Sum(i => i.amount) < pair.Value)
                    return false;
            return true;
        }

        private static bool TakeIntoEscrow(BuildingPrivlidge tc, Dictionary<int, int> cost, List<Item> escrow)
        {
            foreach (var pair in cost)
            {
                if (tc.inventory.Take(escrow, pair.Key, pair.Value) != pair.Value)
                    return false;
            }
            return true;
        }

        private static void ReturnEscrow(BuildingPrivlidge tc, List<Item> escrow)
        {
            foreach (var item in escrow)
                if (!item.MoveToContainer(tc.inventory))
                    item.Drop(tc.transform.position + Vector3.up, Vector3.zero);
        }

        private static string Anchor(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

        private void ShowNotice(BasePlayer player, BuildingPrivlidge tc, string key, params object[] args)
        {
            notices[player.userID] = Message(key, player, args);
            if (HasAccess(player, tc, true))
                ShowUi(player, tc, selectedGrades.TryGetValue(player.userID, out var grade) ? grade : 2);
        }

        private void ShowUi(BasePlayer player, BuildingPrivlidge tc, int selectedGrade = 2)
        {
            CuiHelper.DestroyUi(player, Panel);
            var ui = new CuiElementContainer();
            if (collapsedPanels.Contains(player.userID))
            {
                ui.Add(new CuiButton
                {
                    Button = { Command = "tcbatchupgrade.toggle", Color = "0.08 0.12 0.16 0.94" },
                    RectTransform = { AnchorMin = "0.02 0.86", AnchorMax = "0.20 0.92" },
                    Text = { Text = Message("Expand", player), FontSize = 14, Align = TextAnchor.MiddleCenter }
                }, "Overlay", Panel);
                CuiHelper.AddUi(player, ui);
                return;
            }
            bool containerGrade = selectedGrade == (int)BuildingGrade.Enum.Metal;
            string panel = ui.Add(new CuiPanel
            {
                Image = { Color = "0.08 0.12 0.16 0.94" },
                RectTransform = { AnchorMin = containerGrade ? "0.02 0.32" : "0.02 0.50", AnchorMax = "0.315 0.92" },
                CursorEnabled = true
            }, "Overlay", Panel);
            ui.Add(new CuiLabel
            {
                Text = { Text = Message("MaintenanceTitle", player), FontSize = 16, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = "0.02 0.86", AnchorMax = "0.80 0.98" }
            }, panel);
            ui.Add(new CuiButton
            {
                Button = { Command = "tcbatchupgrade.toggle", Color = "0.24 0.32 0.38 1" },
                RectTransform = { AnchorMin = "0.82 0.88", AnchorMax = "0.98 0.97" },
                Text = { Text = Message("Collapse", player), FontSize = 11, Align = TextAnchor.MiddleCenter }
            }, panel);
            string[] names = { Message("Wood", player), Message("Stone", player),
                Message("Metal", player), Message("Armored", player) };
            for (int grade = 1; grade <= 4; grade++)
            {
                float left = 0.03f + (grade - 1) * 0.245f;
                ui.Add(new CuiButton
                {
                    Button = { Command = "tcbatchupgrade.grade " + grade,
                        Color = selectedGrades.TryGetValue(player.userID, out var chosenGrade) && grade == chosenGrade ?
                            "0.36 0.55 0.42 1" : "0.20 0.42 0.35 1" },
                    RectTransform = { AnchorMin = $"{Anchor(left)} 0.72", AnchorMax = $"{Anchor(left + 0.23f)} 0.84" },
                    Text = { Text = names[grade - 1], FontSize = 16, Align = TextAnchor.MiddleCenter }
                }, panel);
            }
            var options = new List<SkinOption> { new SkinOption { Name = Message("Vanilla", player), Id = 0 } };
            if (settings.Skins.TryGetValue(selectedGrade, out var configured)) options.AddRange(configured);
            for (int index = 0; index < options.Count; index++)
            {
                int row = index / 4;
                int column = index % 4;
                var option = options[index];
                float left = 0.03f + column * 0.245f;
                float top = (containerGrade ? 0.70f : 0.68f) - row * 0.16f;
                bool selected = selections.TryGetValue(player.userID, out var choice) &&
                                choice.Target == (BuildingGrade.Enum)selectedGrade && choice.Skin == option.Id;
                bool owned = AllowedSkin(player, (BuildingGrade.Enum)selectedGrade, option.Id);
                ui.Add(new CuiButton
                {
                    Button = { Command = $"tcbatchupgrade.select {selectedGrade} {option.Id}",
                        Color = selected ? "0.52 0.48 0.24 1" : owned ? "0.32 0.38 0.54 1" : "0.25 0.25 0.25 1" },
                    RectTransform = { AnchorMin = $"{Anchor(left)} {Anchor(top - (containerGrade ? 0.08f : 0.14f))}", AnchorMax = $"{Anchor(left + 0.23f)} {Anchor(top)}" },
                    Text = { Text = SkinName(player, option) + (owned ? "" : "\n(" + Message("Locked", player) + ")"),
                        FontSize = 11, Align = TextAnchor.MiddleCenter }
                }, panel);
            }
            if (containerGrade && selections.TryGetValue(player.userID, out var containerChoice) &&
                IsContainerColour(containerChoice.Target, containerChoice.Skin))
            {
                ui.Add(new CuiLabel
                {
                    Text = { Text = Message("ContainerColour", player), FontSize = 11, Align = TextAnchor.MiddleCenter },
                    RectTransform = { AnchorMin = "0.03 0.56", AnchorMax = "0.48 0.60" }
                }, panel);
                ui.Add(new CuiButton
                {
                    Button = { Command = "tcbatchupgrade.colour 0", Color = containerChoice.Colour == RandomContainerColour ? "0.36 0.55 0.42 1" : "0.30 0.38 0.57 1" },
                    RectTransform = { AnchorMin = "0.52 0.56", AnchorMax = "0.97 0.60" },
                    Text = { Text = Message("RandomColour", player), FontSize = 11, Align = TextAnchor.MiddleCenter }
                }, panel);
                for (int index = 0; index < ColourSwatches.Length; index++)
                {
                    int colour = index + 1;
                    int row = index / 4;
                    int column = index % 4;
                    float left = 0.03f + column * 0.245f;
                    float top = 0.54f - row * 0.055f;
                    string label = (containerChoice.Colour == colour ? "✓ " : "") + ColourName(player, colour);
                    ui.Add(new CuiButton
                    {
                        Button = { Command = "tcbatchupgrade.colour " + colour, Color = ColourSwatches[index] },
                        RectTransform = { AnchorMin = $"{Anchor(left)} {Anchor(top - 0.05f)}", AnchorMax = $"{Anchor(left + 0.23f)} {Anchor(top)}" },
                        Text = { Text = label, Color = colour == 6 || colour == 12 || colour == 13 || colour == 16 ? "0.08 0.08 0.08 1" : "1 1 1 1", FontSize = 10, Align = TextAnchor.MiddleCenter }
                    }, panel);
                }
            }
            string status = notices.TryGetValue(player.userID, out var notice) ? notice :
                Message("ChooseAction", player);
            ui.Add(new CuiLabel
            {
                Text = { Text = status, FontSize = 11, Align = TextAnchor.MiddleCenter },
                RectTransform = { AnchorMin = containerGrade ? "0.03 0.22" : "0.03 0.24", AnchorMax = containerGrade ? "0.97 0.32" : "0.97 0.39" }
            }, panel);
            ui.Add(new CuiButton
            {
                Button = { Command = "tcbatchupgrade.run upgrade", Color = "0.20 0.48 0.34 1" },
                RectTransform = { AnchorMin = "0.03 0.12", AnchorMax = containerGrade ? "0.48 0.21" : "0.48 0.23" },
                Text = { Text = Message("UpgradeButton", player), FontSize = 12, Align = TextAnchor.MiddleCenter }
            }, panel);
            ui.Add(new CuiButton
            {
                Button = { Command = "tcbatchupgrade.run skin", Color = "0.30 0.38 0.57 1" },
                RectTransform = { AnchorMin = "0.52 0.12", AnchorMax = containerGrade ? "0.97 0.21" : "0.97 0.23" },
                Text = { Text = Message("ReskinButton", player), FontSize = 12, Align = TextAnchor.MiddleCenter }
            }, panel);
            ui.Add(new CuiButton
            {
                Button = { Command = "tcbatchupgrade.run repair", Color = "0.45 0.34 0.17 1" },
                RectTransform = { AnchorMin = "0.03 0.02", AnchorMax = "0.69 0.10" },
                Text = { Text = Message("RepairButton", player), FontSize = 11, Align = TextAnchor.MiddleCenter }
            }, panel);
            ui.Add(new CuiButton
            {
                Button = { Command = "tcbatchupgrade.run repairquote", Color = "0.24 0.32 0.38 1" },
                RectTransform = { AnchorMin = "0.72 0.02", AnchorMax = "0.97 0.10" },
                Text = { Text = Message("RepairQuoteButton", player), FontSize = 11, Align = TextAnchor.MiddleCenter }
            }, panel);
            CuiHelper.AddUi(player, ui);
        }

        [ConsoleCommand("tcbatchupgrade.toggle")]
        private void TogglePanel(ConsoleSystem.Arg arg)
        {
            var player = arg.Player();
            if (player == null || !openCupboards.TryGetValue(player.userID, out var tc) ||
                !HasAccess(player, tc, true) || arg.Args?.Length > 0) return;
            if (!collapsedPanels.Add(player.userID)) collapsedPanels.Remove(player.userID);
            ShowUi(player, tc, selectedGrades.TryGetValue(player.userID, out var grade) ? grade : 2);
        }

        [ConsoleCommand("tcbatchupgrade.grade")]
        private void Grade(ConsoleSystem.Arg arg)
        {
            var player = arg.Player();
            if (player == null || !openCupboards.TryGetValue(player.userID, out var tc) ||
                !HasAccess(player, tc, true) || arg.Args == null || arg.Args.Length != 1 ||
                !int.TryParse(arg.Args[0].ToString(), out var number) || number < 1 || number > 4) return;
            // Selecting a grade also selects the default skin, so either action is usable immediately.
            SelectOption(player, tc, number, 0);
        }

        [ConsoleCommand("tcbatchupgrade.select")]
        private void Select(ConsoleSystem.Arg arg)
        {
            var player = arg.Player();
            if (player == null || !openCupboards.TryGetValue(player.userID, out var tc) ||
                !HasAccess(player, tc, true) || arg.Args == null || arg.Args.Length != 2 ||
                !int.TryParse(arg.Args[0].ToString(), out var number) || number < 1 || number > 4 ||
                !ulong.TryParse(arg.Args[1].ToString(), out var skin)) return;
            SelectOption(player, tc, number, skin);
        }

        [ConsoleCommand("tcbatchupgrade.colour")]
        private void SelectColour(ConsoleSystem.Arg arg)
        {
            var player = arg.Player();
            if (player == null || !openCupboards.TryGetValue(player.userID, out var tc) ||
                !HasAccess(player, tc, true) || arg.Args == null || arg.Args.Length != 1 ||
                !int.TryParse(arg.Args[0].ToString(), out var colour) ||
                colour < RandomContainerColour || colour > ColourSwatches.Length ||
                !selections.TryGetValue(player.userID, out var choice) ||
                !IsContainerColour(choice.Target, choice.Skin)) return;
            SelectOption(player, tc, (int)choice.Target, choice.Skin, colour);
        }

        private void SelectOption(BasePlayer player, BuildingPrivlidge tc, int number, ulong skin, int? containerColour = null)
        {
            if (!TryGetBuilding(tc, out var building))
            {
                ShowNotice(player, tc, "NoAccess");
                return;
            }
            var target = (BuildingGrade.Enum)number;
            if (!AllowedSkin(player, target, skin))
            {
                ShowNotice(player, tc, "NotOwned");
                return;
            }
            int colour = NoContainerColour;
            if (IsContainerColour(target, skin))
            {
                colour = containerColour ?? (selections.TryGetValue(player.userID, out var previous) &&
                    previous.Target == target && previous.Skin == skin ? previous.Colour : RandomContainerColour);
            }
            if (!ValidColour(target, skin, colour)) return;
            selectedGrades[player.userID] = number;
            selections[player.userID] = new Selection { Target = target, Skin = skin, Colour = colour };
            QueuePreparation(new Job { Player = player, Cupboard = tc, Building = building,
                Target = target, Skin = skin, Colour = colour }, selections[player.userID], true, false);
        }

        [ConsoleCommand("tcbatchupgrade.run")]
        private void Run(ConsoleSystem.Arg arg)
        {
            var player = arg.Player();
            if (player == null || arg.Args == null || arg.Args.Length != 1) return;
            if (arg.Args[0] == "upgrade") StartJob(player, false);
            else if (arg.Args[0] == "skin") StartJob(player, true);
            else if (arg.Args[0] == "repair") StartRepair(player, false);
            else if (arg.Args[0] == "repairquote") StartRepair(player, true);
        }

        private void StartRepair(BasePlayer player, bool quoteOnly)
        {
            if (!openCupboards.TryGetValue(player.userID, out var tc) || !HasAccess(player, tc, true) ||
                !TryGetBuilding(tc, out var building))
            {
                player.ChatMessage(Message("NoAccess", player));
                return;
            }
            QueuePreparation(new Job { Player = player, Cupboard = tc, Building = building, RepairOnly = true },
                null, quoteOnly, quoteOnly);
        }

        [ChatCommand("tcupconfirm")]
        private void Confirm(BasePlayer player, string command, string[] args)
        {
            StartJob(player, false);
        }

        [ChatCommand("tcupskin")]
        private void Reskin(BasePlayer player, string command, string[] args) => StartJob(player, true);

        private void StartJob(BasePlayer player, bool reskinOnly)
        {
            if (!openCupboards.TryGetValue(player.userID, out var tc) || !HasAccess(player, tc, true) ||
                !TryGetBuilding(tc, out var building))
            {
                player.ChatMessage(Message("NoAccess", player));
                return;
            }
            if (!selections.TryGetValue(player.userID, out var choice))
            {
                ShowNotice(player, tc, "ChooseFirst");
                return;
            }
            if ((jobs.ContainsKey(building.ID) || preparingBuildings.ContainsKey(building.ID)))
            {
                ShowNotice(player, tc, "Busy");
                return;
            }
            if (!AllowedSkin(player, choice.Target, choice.Skin) ||
                !ValidColour(choice.Target, choice.Skin, choice.Colour))
            {
                ShowNotice(player, tc, "SkinUnavailable");
                return;
            }
            QueuePreparation(new Job { Player = player, Cupboard = tc, Building = building,
                Target = choice.Target, Skin = choice.Skin, Colour = choice.Colour, ReskinOnly = reskinOnly },
                choice, false, false);
        }

        private static void ReturnRepairEscrow(BuildingPrivlidge tc, List<Item> escrow, Vector3 refundPosition)
        {
            foreach (var item in escrow)
                if (tc == null || tc.IsDestroyed || tc.inventory == null || !item.MoveToContainer(tc.inventory))
                    item.Drop(refundPosition, Vector3.zero);
            escrow.Clear();
        }

        private bool RepairBlock(Job job, BuildingBlock block)
        {
            var escrow = new List<Item>();
            Vector3 refundPosition = job.Cupboard.transform.position + Vector3.up;
            float oldHealth = 0f;
            bool healAttempted = false;
            try
            {
                if (!RepairEligible(job, block)) { job.Skipped++; return true; }
                if (RepairCoolingDown(block)) { job.RecentlyDamaged++; return true; }
                if (Interface.CallHook("OnStructureRepair", block, job.Player) != null)
                { job.Skipped++; return true; }
                if (!RepairContextValid(job)) { Finish(job, "AccessChanged"); return false; }
                // Repair hooks can alter the entity or permissions; calculate only after rechecking.
                if (!RepairEligible(job, block)) { job.Skipped++; return true; }
                if (RepairCoolingDown(block)) { job.RecentlyDamaged++; return true; }
                var cost = RepairCost(block);
                if (cost == null) { job.Skipped++; return true; }
                if (!CanPay(job.Cupboard, cost)) { job.MissingMaterials++; return true; }
                oldHealth = block.Health();
                float maxHealth = block.MaxHealth();
                var grade = block.grade;
                ulong skin = block.skinID;
                if (!TakeIntoEscrow(job.Cupboard, cost, escrow))
                {
                    ReturnRepairEscrow(job.Cupboard, escrow, refundPosition);
                    job.MissingMaterials++;
                    return true;
                }
                if (!jobs.TryGetValue(job.Building.ID, out var active) || active != job || !RepairContextValid(job))
                {
                    ReturnRepairEscrow(job.Cupboard, escrow, refundPosition);
                    Finish(job, "AccessChanged");
                    return false;
                }
                // Inventory hooks may cause damage, repairs, a grade change or a loss of access.
                if (!RepairEligible(job, block) || block.Health() != oldHealth || block.MaxHealth() != maxHealth ||
                    block.grade != grade || block.skinID != skin || RepairCoolingDown(block))
                {
                    ReturnRepairEscrow(job.Cupboard, escrow, refundPosition);
                    job.Skipped++;
                    return true;
                }
                healAttempted = true;
                block.health = maxHealth;
                foreach (var item in escrow) item.Remove();
                escrow.Clear();
                foreach (var pair in cost)
                    job.Spent[pair.Key] = job.Spent.TryGetValue(pair.Key, out var previous) ? previous + pair.Value : pair.Value;
                job.Upgraded++;
                block.SendNetworkUpdateImmediate();
                return true;
            }
            catch (Exception error)
            {
                // Never return paid materials after a successful (or uncertain) health change.
                if (!healAttempted || (block != null && !block.IsDestroyed && block.Health() <= oldHealth))
                    ReturnRepairEscrow(job.Cupboard, escrow, refundPosition);
                else
                    foreach (var item in escrow) item.Remove();
                PrintError("Batch repair stopped: " + error);
                Finish(job, "Error");
                return false;
            }
        }

        private bool TrySpendBatchBudget()
        {
            if (batchFrame != Time.frameCount)
            { batchFrame = Time.frameCount; blocksThisFrame = 0; preparationsThisFrame = 0; batchClock.Restart(); }
            if (blocksThisFrame >= settings.BlocksPerBatch || (blocksThisFrame > 0 || preparationsThisFrame > 0) && batchClock.Elapsed.TotalMilliseconds >= 2) return false;
            blocksThisFrame++; return true;
        }
        private void Tick(Job job)
        {
            if (!jobs.TryGetValue(job.Building.ID, out var current) || current != job) return;
            if (job.Context != null && !PreparationWorldCurrent(job.Context) || !HasAccess(job.Player, job.Cupboard, true) ||
                !TryGetBuilding(job.Cupboard, out var building) || building != job.Building ||
                (!job.RepairOnly && (!AllowedSkin(job.Player, job.Target, job.Skin) ||
                !ValidColour(job.Target, job.Skin, job.Colour))))
            {
                Finish(job, "AccessChanged");
                return;
            }
            int processed = 0;
            while (processed++ < settings.BlocksPerBatch && job.Blocks.Count > 0 && TrySpendBatchBudget())
            {
                var block = job.Blocks.Dequeue();
                if (job.RepairOnly)
                {
                    if (!RepairBlock(job, block)) return;
                    continue;
                }
                if (!Eligible(job.Player, job.Cupboard, job.Building, block, job.Target, job.Skin, job.Colour, job.ReskinOnly) ||
                    (!job.ReskinOnly && Interface.CallHook("OnStructureUpgrade", block, job.Player, job.Target, job.Skin) != null))
                {
                    job.Skipped++;
                    continue;
                }
                if (!RepairContextValid(job)) { Finish(job, "AccessChanged"); return; }
                if (!Eligible(job.Player, job.Cupboard, job.Building, block, job.Target, job.Skin, job.Colour, job.ReskinOnly))
                { job.Skipped++; continue; }
                var cost = job.ReskinOnly ? new Dictionary<int, int>() : Cost(block, job.Target, job.Skin);
                if (!CanPay(job.Cupboard, cost))
                {
                    job.MissingMaterials++;
                    continue;
                }
                // Hold the exact materials outside the TC until the grade change succeeds.
                var escrow = new List<Item>();
                var oldGrade = block.grade;
                var oldSkin = block.skinID;
                uint oldColour = block.customColour;
                Vector3 refundPosition = job.Cupboard.transform.position + Vector3.up;
                try
                {
                    if (!TakeIntoEscrow(job.Cupboard, cost, escrow))
                    {
                        ReturnRepairEscrow(job.Cupboard, escrow, refundPosition);
                        job.MissingMaterials++;
                        continue;
                    }
                    if (!jobs.TryGetValue(job.Building.ID, out var active) || !ReferenceEquals(active, job) || !RepairContextValid(job))
                    { ReturnRepairEscrow(job.Cupboard, escrow, refundPosition); Finish(job, "AccessChanged"); return; }
                    if (!Eligible(job.Player, job.Cupboard, job.Building, block, job.Target, job.Skin, job.Colour, job.ReskinOnly) ||
                        block.grade != oldGrade || block.skinID != oldSkin || block.customColour != oldColour)
                    { ReturnRepairEscrow(job.Cupboard, escrow, refundPosition); job.Skipped++; continue; }
                    if (block.grade != job.Target || block.skinID != job.Skin)
                        block.ChangeGradeAndSkin(job.Target, job.Skin, false, true);
                    if (IsContainerColour(job.Target, job.Skin))
                    {
                        uint colour = (uint)job.Colour;
                        if (job.Colour == RandomContainerColour)
                        {
                            int rolled = UnityEngine.Random.Range(1, ColourSwatches.Length + 1);
                            if (job.ReskinOnly && oldSkin == ShippingContainerSkin &&
                                oldColour >= 1 && oldColour <= ColourSwatches.Length)
                            {
                                rolled = UnityEngine.Random.Range(1, ColourSwatches.Length);
                                if (rolled >= oldColour) rolled++;
                            }
                            colour = (uint)rolled;
                        }
                        block.SetCustomColour(colour);
                    }
                    if (!job.ReskinOnly)
                    {
                        block.SetHealthToMax();
                        block.ResetUpkeepTime();
                    }
                    block.SendNetworkUpdateImmediate();
                    foreach (var item in escrow) item.Remove();
                    job.Upgraded++;
                }
                catch (Exception error)
                {
                    PrintError("Batch operation failed on a building block: " + error);
                    if (block != null && !block.IsDestroyed && block.grade == oldGrade && block.skinID == oldSkin && block.customColour == oldColour)
                        ReturnRepairEscrow(job.Cupboard, escrow, refundPosition);
                    else
                    {
                        foreach (var item in escrow) item.Remove();
                        PrintError("A block changed during an exception; resources retained for manual review: " + error);
                    }
                    Finish(job, "Error");
                    return;
                }
            }
            if (job.Blocks.Count == 0) Finish(job, null);
            else timer.Once(settings.BatchDelaySeconds, () => Tick(job));
        }

        private void Finish(Job job, string reason)
        {
            if (!jobs.TryGetValue(job.Building.ID, out var current) || current != job) return;
            jobs.Remove(job.Building.ID);
            if (!PreparationRuntimeCurrent() || job.Context != null && !PreparationWorldCurrent(job.Context)) return;
            if (job.Player != null && job.Player.IsConnected)
            {
                string suffix = reason == null ? "" : Message(reason, job.Player);
                if (job.RepairOnly)
                {
                    object[] result = { job.Upgraded, job.MissingMaterials, job.RecentlyDamaged,
                        job.Skipped, Price(job.Player, job.Spent), suffix };
                    if (HasAccess(job.Player, job.Cupboard, true))
                        ShowNotice(job.Player, job.Cupboard, "RepairDone", result);
                    else
                        job.Player.ChatMessage(Message("RepairDone", job.Player, result));
                    return;
                }
                string key = job.ReskinOnly ? "ReskinDone" : "UpgradeDone";
                if (HasAccess(job.Player, job.Cupboard, true))
                    ShowNotice(job.Player, job.Cupboard, key, job.Upgraded, job.MissingMaterials, job.Skipped, suffix);
                else
                    job.Player.ChatMessage(Message(key, job.Player, job.Upgraded, job.MissingMaterials, job.Skipped, suffix));
            }
        }
    }
}
