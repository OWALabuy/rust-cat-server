using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("DomeEvent", "OWALabuy", "1.0.0")]
    [Description("Dome monument PVE event (helicopter + rooftop scientists + dual crates) built on EventCore.")]
    public sealed class DomeEvent : RustPlugin
    {
        private const string EventTag = "DomeEvent";
        private const string PatchId = "owalabuy.domeevent";
        private const string UiName = "DomeEvent.Status";
        private const string HeliPrefab = "assets/prefabs/npc/patrol helicopter/patrolhelicopter.prefab";

        private static readonly FieldInfo TerrainMonumentsField = AccessTools.Field(typeof(TerrainPath), "Monuments");
        private static readonly FieldInfo CrateMapMarkerField = AccessTools.Field(typeof(HackableLockedCrate), "mapMarkerInstance");
        private static readonly FieldInfo HeliSpawnTimeField = AccessTools.Field(typeof(PatrolHelicopterAI), "spawnTime");
        private static readonly FieldInfo HeliTargetSetField = AccessTools.Field(typeof(PatrolHelicopterAI), "_targetSet");

        [PluginReference]
        private Plugin EventCore;

        [PluginReference]
        private Plugin OilRigWaves;

        [PluginReference]
        private Plugin CatExperience;

        [PluginReference]
        private Plugin CatRaidMe;

        private static DomeEvent instance;

        private PluginConfig settings;
        private StoreData store;
        private Harmony harmony;
        private bool dirty;
        private bool dataLoadFailed;
        private bool ready;
        private bool unloading;

        private Timer tickTimer;
        private Timer saveTimer;

        // Bound Dome monument geometry
        private MonumentInfo boundMonument;
        private Vector3 eventCenter;
        private bool layoutResolved;

        // Active encounter state
        private ActiveSession active;
        private ulong activeHeliNetId;
        private bool spawningRewards;
        private readonly Dictionary<ulong, BaseEntity> ownedEntities = new Dictionary<ulong, BaseEntity>();
        private readonly HashSet<ulong> activeCrateIds = new HashSet<ulong>();
        private readonly Dictionary<ulong, string> uiTexts = new Dictionary<ulong, string>();

        private string lastEndReason = "none";

        #region Config & Data Models

        private sealed class Vec3
        {
            public float X;
            public float Y;
            public float Z;

            public Vec3() { }

            public Vec3(float x, float y, float z)
            {
                X = x;
                Y = y;
                Z = z;
            }

            public Vector3 ToVector3() => new Vector3(X, Y, Z);
        }

        private sealed class LayoutConfig
        {
            public bool Verified = false;
            public string MonumentName = "assets/bundled/prefabs/autospawn/monument/small/sphere_tank.prefab";
            public Vec3 CenterOffset = new Vec3(-4.07f, 47.64f, 6.13f);
            public float Radius = 150f;
            public Vec3 InsideBox = new Vec3(-4.07f, 47.64f, 6.13f);
            public Vec3 TopBox = new Vec3(0.24f, 71.64f, -7.27f);
            public Vec3 Helicopter = new Vec3(75.93f, 107.64f, 6.13f);
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<Vec3> GroundNormal = new List<Vec3>();
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<Vec3> GroundHeavy = new List<Vec3>();
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<Vec3> TopNormal = new List<Vec3>
            {
                new Vec3(-1.55f, 71.64f, -7.55f),
                new Vec3(-4.48f, 71.64f, 5.88f)
            };
            [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
            public List<Vec3> TopHeavy = new List<Vec3>
            {
                new Vec3(1.03f, 71.64f, 6.89f),
                new Vec3(6.9f, 71.64f, 1.35f)
            };
        }

        private sealed class ScheduleConfig
        {
            public int MinIntervalSeconds = 1800;
            public int MaxIntervalSeconds = 3600;
            public float IdleSeconds = 3000f;
            public float CombatAbsenceSeconds = 600f;
            public float LootSeconds = 1200f;
            public float LootWarningSeconds = 120f;
            public float HeliRecoverSeconds = 20f;
            public float NpcRecoverSeconds = 15f;
            public float DependencyGraceSeconds = 15f;
            public float PostFinishLootProtectSeconds = 1800f;
            public float FireLifetimeSeconds = 12f;
        }

        private sealed class CombatConfig
        {
            public float HelicopterHealth = 10000f;
            public int HelicopterCrates = 4;
            public float RoofClearanceMetres = 20f;
        }

        private sealed class MarkerConfig
        {
            public string ColorHex = "#FFFF00";
            public string OutlineHex = "#000000";
            public float Alpha = 0.35f;
            public float UpdateIntervalSeconds = 5f;
        }

        private sealed class UiConfig
        {
            public bool Enabled = true;
            public string AnchorMin = "0.35 0.93";
            public string AnchorMax = "0.65 0.975";
            public string BackgroundColor = "0.090 0.094 0.098 0.96";
            public int FontSize = 13;
        }

        private sealed class PluginConfig
        {
            public bool Enabled = false;
            public LayoutConfig Layout = new LayoutConfig();
            public string CratePrefab = "assets/prefabs/deployable/chinooklockedcrate/codelockedhackablecrate.prefab";
            public string NormalScientistPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_oilrig.prefab";
            public string HeavyScientistPrefab = "assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_heavy.prefab";
            public string MarkerName = "大铁球 / Dome / Сфера";
            public bool AllowUnverifiedTesting = false;
            public ScheduleConfig Schedule = new ScheduleConfig();
            public CombatConfig Combat = new CombatConfig();
            public MarkerConfig Marker = new MarkerConfig();
            public UiConfig Ui = new UiConfig();
        }

        private sealed class StoreData
        {
            public string WipeId = string.Empty;
            public uint Seed;
            public uint WorldSize;
            public long NextOpenUnix;
        }

        private enum SessionPhase
        {
            Waiting,
            Helicopter,
            Scientists,
            Settling,
            Looting
        }

        private sealed class ActiveSession
        {
            public string Id;
            public SessionPhase Phase;
            public float OpenUntilRt;
            public float AbsentUntilRt;
            public float LootUntilRt;
            public float HeliOutsideSinceRt;
            public float LastHeliPullAt;
            public float DepMissingSinceRt;
            public float LastMarkerAt;
            public string LastMarkerLabel;
            public string MarkerId;
            public bool LootWarned;
            public bool SettlingQueued;
            public bool HeliDefeated;
            public int SettleRetries;
            public ulong LastValidHeliAttacker;

            public HackableLockedCrate InsideBox;
            public HackableLockedCrate TopBox;
            public PatrolHelicopter Heli;
            public PatrolHelicopterAI HeliAi;
            public readonly List<LootContainer> HeliBoxes = new List<LootContainer>();
            public readonly Dictionary<ulong, ScientistNPC> Npcs = new Dictionary<ulong, ScientistNPC>();
            public readonly Dictionary<ulong, Vector3> NpcHomes = new Dictionary<ulong, Vector3>();
            public readonly Dictionary<ulong, float> NpcOutsideSince = new Dictionary<ulong, float>();
            public readonly HashSet<ulong> DefeatedNpcs = new HashSet<ulong>();
            public readonly HashSet<ulong> Members = new HashSet<ulong>();
            public readonly HashSet<ulong> XpParticipants = new HashSet<ulong>();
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
                PrintWarning("Invalid DomeEvent config; using defaults: " + ex.Message);
                settings = new PluginConfig();
            }

            SanitizeConfig();
        }

        protected override void SaveConfig()
        {
            Config.WriteObject(settings, true);
        }

        private void SanitizeConfig()
        {
            if (settings.Layout == null) settings.Layout = new LayoutConfig();
            if (settings.Layout.TopNormal == null) settings.Layout.TopNormal = new List<Vec3>();
            if (settings.Layout.TopHeavy == null) settings.Layout.TopHeavy = new List<Vec3>();
            if (settings.Layout.GroundNormal == null) settings.Layout.GroundNormal = new List<Vec3>();
            if (settings.Layout.GroundHeavy == null) settings.Layout.GroundHeavy = new List<Vec3>();
            settings.Layout.Radius = Mathf.Clamp(settings.Layout.Radius, 60f, 500f);

            if (settings.Schedule == null) settings.Schedule = new ScheduleConfig();
            if (settings.Combat == null) settings.Combat = new CombatConfig();
            if (settings.Marker == null) settings.Marker = new MarkerConfig();
            if (settings.Ui == null) settings.Ui = new UiConfig();

            if (settings.Schedule.MinIntervalSeconds < 60) settings.Schedule.MinIntervalSeconds = 1800;
            if (settings.Schedule.MaxIntervalSeconds < settings.Schedule.MinIntervalSeconds)
            {
                settings.Schedule.MaxIntervalSeconds = settings.Schedule.MinIntervalSeconds;
            }
            if (settings.Schedule.IdleSeconds < 60f) settings.Schedule.IdleSeconds = 3000f;
            if (settings.Schedule.CombatAbsenceSeconds < 60f) settings.Schedule.CombatAbsenceSeconds = 600f;
            if (settings.Schedule.LootSeconds < 60f) settings.Schedule.LootSeconds = 1200f;
            if (settings.Schedule.LootWarningSeconds < 0f) settings.Schedule.LootWarningSeconds = 120f;
            if (settings.Schedule.HeliRecoverSeconds < 5f) settings.Schedule.HeliRecoverSeconds = 20f;
            if (settings.Schedule.NpcRecoverSeconds < 5f) settings.Schedule.NpcRecoverSeconds = 15f;
            if (settings.Schedule.DependencyGraceSeconds < 5f) settings.Schedule.DependencyGraceSeconds = 15f;
            if (settings.Schedule.PostFinishLootProtectSeconds < 60f) settings.Schedule.PostFinishLootProtectSeconds = 1800f;
            settings.Schedule.FireLifetimeSeconds = Mathf.Clamp(settings.Schedule.FireLifetimeSeconds, 1f, 20f);

            if (settings.Combat.HelicopterHealth < 100f) settings.Combat.HelicopterHealth = 10000f;
            if (settings.Combat.HelicopterCrates < 1) settings.Combat.HelicopterCrates = 4;
            if (settings.Combat.RoofClearanceMetres < 5f) settings.Combat.RoofClearanceMetres = 20f;
            if (settings.Marker.UpdateIntervalSeconds < 1f) settings.Marker.UpdateIntervalSeconds = 5f;
            if (string.IsNullOrWhiteSpace(settings.Ui.BackgroundColor)) settings.Ui.BackgroundColor = "0.090 0.094 0.098 0.96";
        }

        #endregion

        #region Lifecycle & Persistence

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["OpenAnnounce"] = "<color=#F28C52>[Ministry of Peace]</color> Unregistered crates spotted at The Dome! Hack the interior locked crate to claim the event—closes in 50 min if unclaimed.",
                ["Claimed"] = "<color=#F28C52>[Ministry of Peace]</color> Vanguard deployed: down the patrol heli, then clear rooftop hostiles.",
                ["HeliDown"] = "<color=#F28C52>[Ministry of Peace]</color> Patrol Heli down! {0} scientists & {1} heavies dropped on the roof—crash crates unlocked.",
                ["Cleared"] = "<color=#F28C52>[Ministry of Peace]</color> Absolute peace restored at The Dome! Inner and rooftop locked crates are open—Ministry of Peace clears the site in 20 min.",
                ["LootWarn"] = "<color=#F28C52>[Ministry of Peace]</color> Remaining Dome crates will be cleared in 2 min.",
                ["EndCleared"] = "<color=#F28C52>[Ministry of Peace]</color> All Dome supplies secured by loyal residents. Operation closed.",
                ["EndTimedOut"] = "<color=#F28C52>[Ministry of Peace]</color> Dome collection window closed; unclaimed supplies confiscated.",
                ["EndCancelled"] = "<color=#F28C52>[Ministry of Peace]</color> Dome sector sealed early; remaining supplies recalled.",
                ["DepsNotReady"] = "<color=#F28C52>[Ministry of Peace]</color> The Dome operation is temporarily unavailable—try again shortly.",
                ["HudPrefix"] = "Dome | ",
                ["HudClosed"] = "Closed",
                ["HudWaiting"] = "Hack crate to claim · {0}",
                ["HudHeli"] = "Patrol Heli · 1{0}",
                ["HudScientists"] = "Scientists · {0} left{1}",
                ["HudSettling"] = "Unlocking...",
                ["HudLooting"] = "Looting · {0}",
                ["HudEnded"] = "Ended",
                ["HudAbsentTimer"] = " · Forfeit {0}",
                ["HudAbsentPaused"] = " · In zone"
            }, this, "en");

            var zh = new Dictionary<string, string>
            {
                ["OpenAnnounce"] = "<color=#F28C52>[和平部]</color> 大铁球发现未登记物资箱！摸球内密码箱即可接管本次维和行动，50 分钟无人响应自动撤收。",
                ["Claimed"] = "<color=#F28C52>[和平部]</color> 维和先锋已就位：先击落警戒武直，再肃清球顶守军。",
                ["HeliDown"] = "<color=#F28C52>[和平部]</color> 警戒武直已击落！球顶空降 {0} 名常规与 {1} 名重装武装，残骸配给箱已解锁。",
                ["Cleared"] = "<color=#F28C52>[和平部]</color> 大铁球已恢复绝对和平！球内与球顶密码箱全部解锁，20 分钟后和平部将回收现场。",
                ["LootWarn"] = "<color=#F28C52>[和平部]</color> 2 分钟后将清空大铁球剩余配给箱。",
                ["EndCleared"] = "<color=#F28C52>[和平部]</color> 大铁球配给已悉数移交爱国居民，本轮维和行动圆满结案。",
                ["EndTimedOut"] = "<color=#F28C52>[和平部]</color> 大铁球收缴期结束，余留物资已充公归档。",
                ["EndCancelled"] = "<color=#F28C52>[和平部]</color> 大铁球战区因故紧急封闭，未取物资已回收。",
                ["DepsNotReady"] = "<color=#F28C52>[和平部]</color> 大铁球行动暂不可用，请稍后再试。",
                ["HudPrefix"] = "大铁球 | ",
                ["HudClosed"] = "未开放",
                ["HudWaiting"] = "待认领 {0}",
                ["HudHeli"] = "武直阶段 · 剩余 1{0}",
                ["HudScientists"] = "科学家阶段 · 剩余 {0}{1}",
                ["HudSettling"] = "解锁中...",
                ["HudLooting"] = "搜刮剩余 {0}",
                ["HudEnded"] = "已结束",
                ["HudAbsentTimer"] = " · 离场 {0}",
                ["HudAbsentPaused"] = " · 战区内"
            };
            lang.RegisterMessages(zh, this, "zh-CN");
            lang.RegisterMessages(zh, this, "zh");

            var ru = new Dictionary<string, string>
            {
                ["OpenAnnounce"] = "<color=#F28C52>[Министерство мира]</color> На Сфере обнаружены неучтённые припасы! Начните взлом ящика внутри Сферы, чтобы возглавить миротворческую операцию. Срок подачи заявок — 50 мин.",
                ["Claimed"] = "<color=#F28C52>[Министерство мира]</color> Миротворцы на месте! Сбейте патрульный вертолёт, затем уничтожьте охрану на вершине Сферы.",
                ["HeliDown"] = "<color=#F28C52>[Министерство мира]</color> Вертолёт сбит, ящики у обломков разблокированы! На вершине высадились учёные: обычных — {0}, тяжёлых — {1}.",
                ["Cleared"] = "<color=#F28C52>[Министерство мира]</color> На Сфере восстановлен абсолютный мир! Ящики внутри и на вершине разблокированы. Через 20 мин Министерство мира зачистит площадку.",
                ["LootWarn"] = "<color=#F28C52>[Министерство мира]</color> Через 2 мин оставшиеся на Сфере ящики будут убраны.",
                ["EndCleared"] = "<color=#F28C52>[Министерство мира]</color> Все припасы со Сферы переданы жителям-патриотам. Миротворческая операция успешно завершена.",
                ["EndTimedOut"] = "<color=#F28C52>[Министерство мира]</color> Время операции на Сфере истекло. Невостребованные припасы конфискованы.",
                ["EndCancelled"] = "<color=#F28C52>[Министерство мира]</color> Сфера досрочно опечатана. Оставшиеся припасы изъяты.",
                ["DepsNotReady"] = "<color=#F28C52>[Министерство мира]</color> Операция на Сфере временно недоступна. Попробуйте позже.",
                ["HudPrefix"] = "Сфера | ",
                ["HudClosed"] = "Закрыто",
                ["HudWaiting"] = "На захват: {0}",
                ["HudHeli"] = "Вертолёт: 1{0}",
                ["HudScientists"] = "Учёных: {0}{1}",
                ["HudSettling"] = "Разблокировка…",
                ["HudLooting"] = "На сбор: {0}",
                ["HudEnded"] = "Завершено",
                ["HudAbsentTimer"] = " · До отмены {0}",
                ["HudAbsentPaused"] = " · В зоне"
            };
            lang.RegisterMessages(ru, this, "ru");
        }

        private string Msg(BasePlayer player, string key, params object[] args)
        {
            string code = lang.GetLanguage(player?.UserIDString) ?? "en";
            string fmt = lang.GetMessageByLanguage(key, this,
                code.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : code);
            return args == null || args.Length == 0 ? fmt : string.Format(CultureInfo.InvariantCulture, fmt, args);
        }

        private void BroadcastKey(string key, params object[] args)
        {
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p == null || p.IsNpc || !p.IsConnected) continue;
                SendReply(p, Msg(p, key, args));
            }
        }

        private void SayMembersKey(ActiveSession s, string key, params object[] args)
        {
            if (s == null) return;
            foreach (ulong id in s.Members)
            {
                BasePlayer p = BasePlayer.FindByID(id);
                if (p != null && p.IsConnected) SendReply(p, Msg(p, key, args));
            }
        }

        private bool sessionHooksSubscribed = true;
        private bool combatHooksSubscribed = true;

        private static readonly string[] SessionHookNames =
        {
            nameof(CanHackCrate),
            nameof(OnEntityKill)
        };

        private static readonly string[] CombatHookNames =
        {
            nameof(CanEntityTakeDamage),
            nameof(OnEntityTakeDamage),
            nameof(OnNpcTarget),
            nameof(CanHelicopterTarget),
            nameof(CanHelicopterStrafeTarget),
            nameof(OnHelicopterTarget),
            nameof(OnPatrolHelicopterKill),
            nameof(OnEntityDeath),
            nameof(OnEntitySpawned),
            nameof(OnCorpsePopulate)
        };

        private void SetSessionHooks(bool enabled)
        {
            if (sessionHooksSubscribed == enabled) return;
            sessionHooksSubscribed = enabled;
            for (int i = 0; i < SessionHookNames.Length; i++)
            {
                if (enabled) Subscribe(SessionHookNames[i]);
                else Unsubscribe(SessionHookNames[i]);
            }
        }

        private void SetCombatHooks(bool enabled)
        {
            if (combatHooksSubscribed == enabled) return;
            combatHooksSubscribed = enabled;
            for (int i = 0; i < CombatHookNames.Length; i++)
            {
                if (enabled) Subscribe(CombatHookNames[i]);
                else Unsubscribe(CombatHookNames[i]);
            }
        }

        private void Init()
        {
            instance = this;
        }

        private void OnServerInitialized()
        {
            instance = this;
            unloading = false;
            SetCombatHooks(false);
            SetSessionHooks(false);

            LoadStore();
            ResolveMonumentLayout();
            InstallPatches();

            EventCore?.Call("SetEventFireLifetime", EventTag, settings.Schedule.FireLifetimeSeconds);

            if (settings.Enabled && settings.AllowUnverifiedTesting && !settings.Layout.Verified)
            {
                PrintWarning("Unverified Dome layout testing enabled; flight and NPC positions require in-game verification.");
            }

            tickTimer = timer.Every(1f, Tick);
            saveTimer = timer.Every(30f, () => SaveStore(false));
            ready = true;
        }

        private void OnNewSave(string filename)
        {
            EndSession("新档重置", true);
            boundMonument = null;
            layoutResolved = false;
            ResolveMonumentLayout();

            if (dataLoadFailed) return;

            store = CreateFreshStore();
            dirty = true;
            SaveStore(true);
        }

        private void OnServerSave()
        {
            SaveStore(false);
        }

        private void Unload()
        {
            unloading = true;
            ready = false;

            tickTimer?.Destroy();
            tickTimer = null;
            saveTimer?.Destroy();
            saveTimer = null;

            try
            {
                EndSession("插件卸载", true);
            }
            catch (Exception ex)
            {
                PrintError("Error ending DomeEvent session during Unload: " + ex.Message);
            }
            finally
            {
                try
                {
                    SaveStore(false);
                }
                catch (Exception ex)
                {
                    PrintError("Failed to save DomeEvent data during Unload: " + ex.Message);
                }
                finally
                {
                    try
                    {
                        ClearAllUi();
                    }
                    catch (Exception ex)
                    {
                        PrintError("Error clearing DomeEvent UI during Unload: " + ex.Message);
                    }

                    if (harmony != null)
                    {
                        try
                        {
                            harmony.UnpatchAll(PatchId);
                        }
                        catch (Exception ex)
                        {
                            PrintError("Error unpatching DomeEvent Harmony hooks: " + ex.Message);
                        }
                        harmony = null;
                    }

                    // Preserve EventCore loot claims on corpses/debris while cleaning active entities
                    try
                    {
                        EventCore?.Call("CleanupEvent", EventTag, false);
                    }
                    catch (Exception ex)
                    {
                        PrintError("Error cleaning up DomeEvent via EventCore during Unload: " + ex.Message);
                    }

                    ownedEntities.Clear();
                    activeCrateIds.Clear();
                    activeHeliNetId = 0UL;
                    spawningRewards = false;
                    instance = null;
                }
            }
        }

        private void OnPluginLoaded(Plugin plugin)
        {
            if (plugin != null && plugin.Name == "EventCore")
            {
                EventCore?.Call("SetEventFireLifetime", EventTag, settings.Schedule.FireLifetimeSeconds);
                ActiveSession s = active;
                if (s != null)
                {
                    foreach (BaseEntity ent in ownedEntities.Values)
                    {
                        if (ent != null && !ent.IsDestroyed)
                        {
                            EventCore?.Call("RegisterEntity", ent, EventTag, 0UL, null, s.Id);
                        }
                    }
                    if (s.Heli != null && !s.Heli.IsDestroyed)
                    {
                        EventCore?.Call("SetHeliEscortMode", s.Heli, false);
                    }
                    s.DepMissingSinceRt = 0f;
                }
            }
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            if (player == null) return;
            if (uiTexts.Remove(player.userID))
            {
                CuiHelper.DestroyUi(player, UiName);
            }
        }

        private void LoadStore()
        {
            dataLoadFailed = false;
            string wipeId = SaveRestore.WipeId ?? string.Empty;

            if (!Interface.Oxide.DataFileSystem.ExistsDatafile(Name))
            {
                store = CreateFreshStore();
                dirty = true;
                return;
            }

            StoreData loaded;
            try
            {
                loaded = Interface.Oxide.DataFileSystem.ReadObject<StoreData>(Name);
            }
            catch (Exception ex)
            {
                dataLoadFailed = true;
                PrintError("Failed reading existing DomeEvent schedule data; write-back locked to protect original save: " + ex.Message);
                store = CreateFreshStore();
                return;
            }

            if (loaded == null)
            {
                dataLoadFailed = true;
                PrintError("DomeEvent data file exists but deserialized to null; write-back locked to protect original save.");
                store = CreateFreshStore();
                return;
            }

            bool sameWipe = !string.IsNullOrEmpty(wipeId)
                && loaded.WipeId == wipeId
                && loaded.Seed == World.Seed
                && loaded.WorldSize == World.Size;

            store = sameWipe ? loaded : CreateFreshStore();
            if (store.NextOpenUnix <= 0) ScheduleNextOpen();
            if (!sameWipe) dirty = true;
        }

        private StoreData CreateFreshStore()
        {
            long now = NowUnix();
            int delay = UnityEngine.Random.Range(settings.Schedule.MinIntervalSeconds, settings.Schedule.MaxIntervalSeconds + 1);
            return new StoreData
            {
                WipeId = SaveRestore.WipeId ?? string.Empty,
                Seed = World.Seed,
                WorldSize = World.Size,
                NextOpenUnix = now + delay
            };
        }

        private void SaveStore(bool force)
        {
            if (dataLoadFailed || store == null || (!dirty && !force)) return;
            try
            {
                Interface.Oxide.DataFileSystem.WriteObject(Name, store);
                dirty = false;
            }
            catch (Exception ex)
            {
                PrintError("Failed to save DomeEvent data: " + ex.Message);
            }
        }

        private void ScheduleNextOpen()
        {
            if (store == null) return;
            long now = NowUnix();
            int delay = UnityEngine.Random.Range(settings.Schedule.MinIntervalSeconds, settings.Schedule.MaxIntervalSeconds + 1);
            store.NextOpenUnix = now + delay;
            dirty = true;
        }

        #endregion

        #region Minimal Guarded Harmony Patches (Heli Local Flight Only)

        private void InstallPatches()
        {
            harmony = new Harmony(PatchId);
            try
            {
                MethodInfo patrolEnter = AccessTools.Method(typeof(PatrolHelicopterAI), "State_Patrol_Enter", Type.EmptyTypes);
                if (patrolEnter != null)
                {
                    harmony.Patch(patrolEnter, prefix: new HarmonyMethod(AccessTools.Method(typeof(DomeEvent), nameof(HeliPatrolEnterPrefix))));
                }

                MethodInfo setDest = AccessTools.Method(typeof(PatrolHelicopterAI), "SetTargetDestination", new[] { typeof(Vector3), typeof(float), typeof(float) });
                if (setDest != null)
                {
                    harmony.Patch(setDest, prefix: new HarmonyMethod(AccessTools.Method(typeof(DomeEvent), nameof(HeliSetDestinationPrefix))));
                }
            }
            catch (Exception ex)
            {
                harmony.UnpatchAll(PatchId);
                harmony = null;
                PrintError("Failed to install DomeEvent Harmony patches: " + ex.Message);
            }
        }

        private static bool HeliPatrolEnterPrefix(PatrolHelicopterAI __instance)
        {
            DomeEvent plugin = instance;
            if (plugin == null || plugin.activeHeliNetId == 0UL || __instance?.helicopterBase?.net == null) return true;
            if (__instance.helicopterBase.net.ID.Value != plugin.activeHeliNetId) return true;

            plugin.StartLocalOrbit(__instance);
            return false;
        }

        private static bool HeliSetDestinationPrefix(PatrolHelicopterAI __instance, ref Vector3 targetDest)
        {
            DomeEvent plugin = instance;
            if (plugin == null || plugin.activeHeliNetId == 0UL || __instance?.helicopterBase?.net == null) return true;
            if (__instance.helicopterBase.net.ID.Value != plugin.activeHeliNetId) return true;

            targetDest = plugin.ClampHeliDestination(targetDest);
            return true;
        }

        #endregion

        #region Public Interop APIs

        [HookMethod("IsSpawningRewards")]
        public bool IsSpawningRewards()
        {
            return spawningRewards;
        }

        [HookMethod("OwnsEntity")]
        public bool OwnsEntity(BaseEntity entity)
        {
            if (entity?.net == null) return false;
            if (ownedEntities.ContainsKey(entity.net.ID.Value)) return true;
            return EventCore?.Call("GetEntityEventTag", entity) as string == EventTag;
        }

        [HookMethod("OwnsDamage")]
        public bool OwnsDamage(HitInfo hit)
        {
            return IsOurDamageSource(hit);
        }

        #endregion

        #region Monument Binding & Validation

        private bool ResolveMonumentLayout()
        {
            if (layoutResolved && boundMonument != null) return true;
            boundMonument = null;
            layoutResolved = false;

            List<MonumentInfo> monuments = TerrainMeta.Path != null ? TerrainMonumentsField?.GetValue(TerrainMeta.Path) as List<MonumentInfo> : null;
            if (monuments == null || string.IsNullOrEmpty(settings.Layout?.MonumentName)) return false;

            MonumentInfo found = null;
            int matches = 0;
            foreach (MonumentInfo m in monuments)
            {
                if (m != null && string.Equals(m.name, settings.Layout.MonumentName, StringComparison.OrdinalIgnoreCase))
                {
                    found = m;
                    matches++;
                }
            }

            if (matches != 1 || found == null) return false;

            LayoutConfig layout = settings.Layout;
            if (layout.TopNormal.Count + layout.TopHeavy.Count + layout.GroundNormal.Count + layout.GroundHeavy.Count == 0)
            {
                return false;
            }

            Vector3 center = found.transform.TransformPoint(layout.CenterOffset.ToVector3());
            float maxOffset = layout.Radius - 10f;
            if (!IsPointValid(found, center, layout.InsideBox, maxOffset)) return false;
            if (!IsPointValid(found, center, layout.TopBox, maxOffset)) return false;
            if (!IsPointValid(found, center, layout.Helicopter, maxOffset)) return false;

            foreach (Vec3 v in layout.TopNormal) if (!IsPointValid(found, center, v, maxOffset)) return false;
            foreach (Vec3 v in layout.TopHeavy) if (!IsPointValid(found, center, v, maxOffset)) return false;
            foreach (Vec3 v in layout.GroundNormal) if (!IsPointValid(found, center, v, maxOffset)) return false;
            foreach (Vec3 v in layout.GroundHeavy) if (!IsPointValid(found, center, v, maxOffset)) return false;

            boundMonument = found;
            eventCenter = center;
            layoutResolved = true;
            return true;
        }

        private static bool IsPointValid(MonumentInfo monument, Vector3 center, Vec3 local, float maxDist)
        {
            if (local == null) return false;
            Vector3 v = local.ToVector3();
            if (float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z)) return false;
            Vector3 world = monument.transform.TransformPoint(v);
            return FlatDistance(world, center) <= maxDist;
        }

        private Vector3 WorldPoint(Vec3 local)
        {
            return boundMonument != null ? boundMonument.transform.TransformPoint(local.ToVector3()) : Vector3.zero;
        }

        private bool IsLayoutAllowed()
        {
            return settings.Layout.Verified || settings.AllowUnverifiedTesting;
        }

        private bool AreDependenciesReady(bool requireRewards)
        {
            if (EventCore == null || !EventCore.IsLoaded) return false;
            if (!requireRewards) return true;

            if (OilRigWaves == null || !OilRigWaves.IsLoaded) return false;
            if (!(OilRigWaves.Call("IsReady") is bool oilReady && oilReady)) return false;

            return true;
        }

        private bool IsPlayerNearbyCenter()
        {
            foreach (BasePlayer p in BasePlayer.activePlayerList)
            {
                if (p != null && !p.IsNpc && FlatDistance(p.transform.position, eventCenter) <= settings.Layout.Radius)
                {
                    return true;
                }
            }
            return false;
        }

        #endregion

        #region Console Commands

        [ConsoleCommand("dome.inspect")]
        private void CmdInspect(ConsoleSystem.Arg arg)
        {
            BasePlayer caller = arg.Player();
            if (caller != null && !caller.IsAdmin) return;

            ResolveMonumentLayout();
            long now = NowUnix();
            long nextIn = store != null ? Math.Max(0L, store.NextOpenUnix - now) : 0L;

            var lines = new List<string>
            {
                $"DomeEvent v{Version} Enabled={settings.Enabled} Verified={settings.Layout.Verified} AllowTest={settings.AllowUnverifiedTesting}",
                $"Deps: EventCore={EventCore?.IsLoaded == true} OilRigWaves={OilRigWaves?.IsLoaded == true} RewardDepsReady={AreDependenciesReady(true)}",
                $"Layout: Resolved={layoutResolved} Center={eventCenter:F1} Radius={settings.Layout.Radius:0} NextIn={nextIn}s Online={BasePlayer.activePlayerList.Count} Nearby={IsPlayerNearbyCenter()}",
                $"Session: {(active == null ? "none" : $"{active.Id} Phase={active.Phase} Members={active.Members.Count} Status={BuildStatusText(active)}")} LastEnd={lastEndReason}"
            };

            if (active?.Heli != null && !active.Heli.IsDestroyed)
            {
                float dist = FlatDistance(active.Heli.transform.position, eventCenter);
                lines.Add($"Heli: pos={active.Heli.transform.position:F1} flatDist={dist:F1}m state={active.HeliAi?._currentState} hp={active.Heli.health:0}/{active.Heli.MaxHealth():0}");
            }

            List<MonumentInfo> monuments = TerrainMeta.Path != null ? TerrainMonumentsField?.GetValue(TerrainMeta.Path) as List<MonumentInfo> : null;
            if (caller != null && monuments != null)
            {
                MonumentInfo nearest = null;
                float best = float.PositiveInfinity;
                foreach (MonumentInfo m in monuments)
                {
                    if (m == null) continue;
                    float d = Vector3.Distance(caller.transform.position, m.transform.position);
                    if (d < best) { best = d; nearest = m; }
                }
                if (nearest != null)
                {
                    Vector3 local = nearest.transform.InverseTransformPoint(caller.transform.position);
                    lines.Add($"NearestMonument={nearest.name} World={caller.transform.position:F2} Local={local:F2} Seed={World.Seed} Size={World.Size}");
                }
            }

            arg.ReplyWith(string.Join("\n", lines));
        }

        [ConsoleCommand("dome.testopen")]
        private void CmdTestOpen(ConsoleSystem.Arg arg)
        {
            if (arg.Player() != null) return;
            if (!settings.Enabled || !settings.AllowUnverifiedTesting)
            {
                arg.ReplyWith("Refused: requires Enabled=true and AllowUnverifiedTesting=true.");
                return;
            }
            if (!AreDependenciesReady(true) || !ResolveMonumentLayout())
            {
                arg.ReplyWith("Refused: dependencies or Dome monument layout not ready.");
                return;
            }
            if (active != null)
            {
                arg.ReplyWith("Refused: a DomeEvent session is already active (" + active.Phase + ").");
                return;
            }

            store.NextOpenUnix = NowUnix();
            dirty = true;
            arg.ReplyWith("DomeEvent scheduled to open immediately once an online player is present and the Dome area is clear.");
        }

        #endregion

        #region Session Lifecycle & Tick

        private void Tick()
        {
            if (!ready || unloading) return;

            if (!layoutResolved && !ResolveMonumentLayout()) return;

            float rtNow = Time.realtimeSinceStartup;
            long unixNow = NowUnix();

            if (active == null)
            {
                if (!settings.Enabled || !IsLayoutAllowed()) return;
                if (store == null || unixNow < store.NextOpenUnix) return;
                if (BasePlayer.activePlayerList.Count == 0) return;
                if (IsPlayerNearbyCenter()) return;
                if (!AreDependenciesReady(true)) return;

                OpenWaitingSession();
                return;
            }

            ActiveSession s = active;

            // Tolerate brief hot-reloads of EventCore; only abort if core protection stays absent past grace period.
            if (!AreDependenciesReady(false))
            {
                if (s.DepMissingSinceRt <= 0f) s.DepMissingSinceRt = rtNow;
                if (rtNow - s.DepMissingSinceRt >= settings.Schedule.DependencyGraceSeconds)
                {
                    EndSession("EventCore 保护依赖持续不可用", true);
                    return;
                }
            }
            else
            {
                s.DepMissingSinceRt = 0f;
            }

            switch (s.Phase)
            {
                case SessionPhase.Waiting:
                    if (s.InsideBox == null || s.InsideBox.IsDestroyed)
                    {
                        EndSession("球内密码箱异常消失", true);
                        return;
                    }
                    if (rtNow >= s.OpenUntilRt)
                    {
                        EndSession("无人认领超时关闭", false);
                        return;
                    }
                    break;

                case SessionPhase.Helicopter:
                    TickAbsenceTimer(s, rtNow);
                    if (active != s) return;
                    TickHelicopter(s, rtNow);
                    break;

                case SessionPhase.Scientists:
                    TickAbsenceTimer(s, rtNow);
                    if (active != s) return;
                    TickScientists(s, rtNow);
                    break;

                case SessionPhase.Settling:
                    // Handled by 0.5s settlement timer
                    break;

                case SessionPhase.Looting:
                    if (AreAllSessionCratesEmpty(s))
                    {
                        EndSession("所有活动箱已取空", false);
                        return;
                    }
                    if (!s.LootWarned && settings.Schedule.LootWarningSeconds > 0f && s.LootUntilRt - rtNow <= settings.Schedule.LootWarningSeconds)
                    {
                        s.LootWarned = true;
                        SayMembersKey(s, "LootWarn");
                    }
                    if (rtNow >= s.LootUntilRt)
                    {
                        EndSession("搜刮时间结束", false);
                        return;
                    }
                    break;
            }

            if (active == s)
            {
                UpdateMemberUi(s);
                if (rtNow - s.LastMarkerAt >= settings.Marker.UpdateIntervalSeconds)
                {
                    UpdateMapMarker(s, false);
                }
            }
        }

        private void OpenWaitingSession()
        {
            float rtNow = Time.realtimeSinceStartup;
            var s = new ActiveSession
            {
                Id = Guid.NewGuid().ToString("N"),
                Phase = SessionPhase.Waiting,
                OpenUntilRt = rtNow + settings.Schedule.IdleSeconds
            };
            active = s;
            SetSessionHooks(true);

            try
            {
                HackableLockedCrate inside = SpawnEventCrate(s, WorldPoint(settings.Layout.InsideBox));
                if (inside == null) throw new InvalidOperationException("Failed to spawn Dome inside crate");
                s.InsideBox = inside;

                UpdateMapMarker(s, true);
                BroadcastKey("OpenAnnounce");
            }
            catch (Exception ex)
            {
                PrintError("DomeEvent open failed: " + ex);
                EndSession("活动开启失败", true);
            }
        }

        private void ClaimSession(ActiveSession s, BasePlayer player)
        {
            SetCombatHooks(true);
            s.Members.Clear();
            foreach (ulong id in GetCurrentTeam(player.userID))
            {
                s.Members.Add(id);
            }

            // Show crate visually hacking (no native HackProgress)
            if (s.InsideBox != null && !s.InsideBox.IsDestroyed)
            {
                using (var flags = s.InsideBox.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
                {
                    flags.Set(BaseEntity.Flags.Reserved1, true);
                    flags.Set(BaseEntity.Flags.Reserved3, false);
                    flags.Set(BaseEntity.Flags.Locked, false);
                }
                s.InsideBox.isLootable = false;
                s.InsideBox.SendNetworkUpdate();
            }

            if (!SpawnDomeHelicopter(s))
            {
                EndSession("活动武直生成失败", true);
                return;
            }

            s.Phase = SessionPhase.Helicopter;
            s.AbsentUntilRt = 0f;
            UpdateMapMarker(s, false);
            UpdateMemberUi(s);
            SayMembersKey(s, "Claimed");
        }

        private bool SpawnDomeHelicopter(ActiveSession s)
        {
            Vector3 spawnPos = WorldPoint(settings.Layout.Helicopter);
            PatrolHelicopter heli = GameManager.server.CreateEntity(HeliPrefab, spawnPos) as PatrolHelicopter;
            if (heli == null) return false;

            heli.enableSaving = false;
            heli.maxCratesToSpawn = settings.Combat.HelicopterCrates;

            PatrolHelicopterAI preAi = heli.GetComponent<PatrolHelicopterAI>();
            if (preAi != null)
            {
                preAi.hasInterestZone = true;
                preAi.interestZoneOrigin = ClampHeliDestination(eventCenter);
            }

            heli.Spawn();
            heli.InitializeHealth(settings.Combat.HelicopterHealth, settings.Combat.HelicopterHealth);

            PatrolHelicopterAI ai = heli.GetComponent<PatrolHelicopterAI>();
            if (ai == null)
            {
                heli.maxCratesToSpawn = 0;
                heli.Kill();
                return false;
            }

            s.Heli = heli;
            s.HeliAi = ai;
            activeHeliNetId = heli.net.ID.Value;

            RegisterOwnedEntity(heli);
            // Register in EventCore escort map with orbiting=false so GetCloseMonument returns null (local crash!)
            EventCore?.Call("SetHeliEscortMode", heli, false);

            ai.ExitCurrentState();
            StartLocalOrbit(ai);
            return true;
        }

        private void StartLocalOrbit(PatrolHelicopterAI ai)
        {
            if (ai == null) return;
            ai.hasInterestZone = true;
            ai.interestZoneOrigin = ClampHeliDestination(eventCenter);
            ai.State_Orbit_Enter(Mathf.Min(80f, settings.Layout.Radius * 0.5f));
            ai.SetTargetDestination(ClampHeliDestination(eventCenter), 2f, 1f);
        }

        private Vector3 ClampHeliDestination(Vector3 raw)
        {
            Vector3 offset = raw - eventCenter;
            Vector2 horiz = new Vector2(offset.x, offset.z);
            float maxHoriz = Mathf.Min(90f, settings.Layout.Radius * 0.6f);
            if (horiz.magnitude > maxHoriz)
            {
                horiz = horiz.normalized * maxHoriz;
            }

            float roofRel = WorldPoint(settings.Layout.TopBox).y - eventCenter.y;
            float lowY = roofRel + settings.Combat.RoofClearanceMetres;
            float highY = Mathf.Max(lowY, Mathf.Min(80f, settings.Layout.Radius * 0.55f));
            float clampedY = Mathf.Clamp(offset.y, lowY, highY);

            return eventCenter + new Vector3(horiz.x, clampedY, horiz.y);
        }

        private void TickHelicopter(ActiveSession s, float rtNow)
        {
            if (s.Heli == null || s.Heli.IsDestroyed)
            {
                if (s.HeliDefeated || s.HeliBoxes.Count > 0)
                {
                    StartScientistsPhase(s);
                }
                else
                {
                    EndSession("武直异常消失", true);
                }
                return;
            }

            PatrolHelicopterAI ai = s.HeliAi;
            if (ai == null) return;

            HeliSpawnTimeField?.SetValue(ai, Time.realtimeSinceStartup);

            if (s.HeliDefeated)
            {
                s.HeliOutsideSinceRt = 0f;
                return;
            }
            if (ai.IsDead || ai._currentState == PatrolHelicopterAI.aiState.DEATH)
            {
                DetonateDomeHelicopter(s, s.Heli, null);
                return;
            }

            if (ai._targetList != null)
            {
                HashSet<BasePlayer> targetSet = HeliTargetSetField?.GetValue(ai) as HashSet<BasePlayer>;
                for (int i = ai._targetList.Count - 1; i >= 0; i--)
                {
                    BasePlayer target = ai._targetList[i]?.ply;
                    if (!IsFighter(s, target))
                    {
                        ai._targetList.RemoveAt(i);
                        if (target != null) targetSet?.Remove(target);
                    }
                }
            }
            if (ai.strafe_target != null && !IsFighter(s, ai.strafe_target))
            {
                ai.strafe_target = null;
            }

            if (FlatDistance(s.Heli.transform.position, eventCenter) > settings.Layout.Radius)
            {
                if (s.HeliOutsideSinceRt <= 0f) s.HeliOutsideSinceRt = rtNow;

                if (rtNow - s.LastHeliPullAt >= 3f)
                {
                    s.LastHeliPullAt = rtNow;
                    ai.strafe_target = null;
                    ai.ExitCurrentState();
                    StartLocalOrbit(ai);
                }

                if (rtNow - s.HeliOutsideSinceRt >= settings.Schedule.HeliRecoverSeconds)
                {
                    Vector3 recoverPos = WorldPoint(settings.Layout.Helicopter);
                    s.Heli.transform.position = recoverPos;
                    s.Heli.transform.hasChanged = true;
                    s.Heli.SendNetworkUpdate();
                    ai.strafe_target = null;
                    ai.ExitCurrentState();
                    StartLocalOrbit(ai);
                    s.HeliOutsideSinceRt = 0f;
                    s.LastHeliPullAt = rtNow;
                    Puts($"Recovered Dome helicopter back to orbit for session {s.Id}.");
                }
            }
            else
            {
                s.HeliOutsideSinceRt = 0f;
            }
        }

        private void StartScientistsPhase(ActiveSession s)
        {
            if (s.Phase != SessionPhase.Helicopter) return;

            s.Phase = SessionPhase.Scientists;
            activeHeliNetId = 0UL;

            try
            {
                SpawnScientistGroup(s, settings.Layout.TopNormal, settings.NormalScientistPrefab);
                SpawnScientistGroup(s, settings.Layout.TopHeavy, settings.HeavyScientistPrefab);
                SpawnScientistGroup(s, settings.Layout.GroundNormal, settings.NormalScientistPrefab);
                SpawnScientistGroup(s, settings.Layout.GroundHeavy, settings.HeavyScientistPrefab);

                if (s.Npcs.Count == 0)
                {
                    BeginSettlement(s);
                    return;
                }

                UpdateMapMarker(s, false);
                UpdateMemberUi(s);
                SayMembersKey(s, "HeliDown", settings.Layout.TopNormal.Count, settings.Layout.TopHeavy.Count);
            }
            catch (Exception ex)
            {
                PrintError("DomeEvent scientist spawn failed: " + ex);
                EndSession("科学家增援生成失败", true);
            }
        }

        private void SpawnScientistGroup(ActiveSession s, List<Vec3> positions, string prefab)
        {
            if (positions == null || positions.Count == 0) return;

            foreach (Vec3 local in positions)
            {
                Vector3 pos = WorldPoint(local);
                ScientistNPC npc = GameManager.server.CreateEntity(prefab, pos, Quaternion.identity) as ScientistNPC;
                if (npc == null) throw new InvalidOperationException("Failed to spawn scientist prefab: " + prefab);

                npc.enableSaving = false;
                npc.Spawn();
                RegisterOwnedEntity(npc);

                ulong id = npc.net.ID.Value;
                s.Npcs[id] = npc;
                s.NpcHomes[id] = pos;
            }
        }

        private void TickScientists(ActiveSession s, float rtNow)
        {
            foreach (KeyValuePair<ulong, ScientistNPC> pair in new List<KeyValuePair<ulong, ScientistNPC>>(s.Npcs))
            {
                ulong id = pair.Key;
                if (s.DefeatedNpcs.Contains(id)) continue;

                ScientistNPC npc = pair.Value;
                if (npc == null || npc.IsDestroyed || npc.IsDead())
                {
                    s.DefeatedNpcs.Add(id);
                    continue;
                }

                if (FlatDistance(npc.transform.position, eventCenter) > settings.Layout.Radius)
                {
                    if (!s.NpcOutsideSince.ContainsKey(id)) s.NpcOutsideSince[id] = rtNow;
                    Vector3 home = s.NpcHomes.TryGetValue(id, out Vector3 savedHome) ? savedHome : eventCenter;
                    npc.Brain?.Navigator?.SetDestination(home, BaseNavigator.NavigationSpeed.Fast);
                    if (rtNow - s.NpcOutsideSince[id] >= settings.Schedule.NpcRecoverSeconds)
                    {
                        npc.Brain?.Navigator?.Stop();
                        npc.ServerPosition = home;
                        npc.transform.position = home;
                        npc.Brain?.Navigator?.PlaceOnNavMesh(2f);
                        npc.SendNetworkUpdate();
                        s.NpcOutsideSince.Remove(id);
                    }
                }
                else
                {
                    s.NpcOutsideSince.Remove(id);
                }
            }

            if (s.DefeatedNpcs.Count >= s.Npcs.Count)
            {
                BeginSettlement(s);
            }
        }

        private void BeginSettlement(ActiveSession s)
        {
            if (s.SettlingQueued || s.Phase == SessionPhase.Looting) return;
            s.SettlingQueued = true;
            s.Phase = SessionPhase.Settling;
            UpdateMapMarker(s, false);
            UpdateMemberUi(s);

            EventCore?.Call("ClearEventFire", EventTag);

            HackableLockedCrate top = SpawnEventCrate(s, WorldPoint(settings.Layout.TopBox));
            if (top == null)
            {
                EndSession("球顶密码箱生成失败", true);
                return;
            }
            s.TopBox = top;

            string sessionId = s.Id;
            timer.Once(0.5f, () => FinalizeSettlement(sessionId));
        }

        private void FinalizeSettlement(string sessionId)
        {
            if (unloading || active == null || active.Id != sessionId || active.Phase != SessionPhase.Settling) return;
            ActiveSession s = active;

            if (s.InsideBox == null || s.InsideBox.IsDestroyed || s.TopBox == null || s.TopBox.IsDestroyed)
            {
                EndSession("主密码箱缺失，结算中断", true);
                return;
            }

            if (!AreDependenciesReady(true))
            {
                int maxRetries = Math.Max(1, Mathf.CeilToInt(settings.Schedule.DependencyGraceSeconds));
                if (s.SettleRetries < maxRetries)
                {
                    s.SettleRetries++;
                    timer.Once(1f, () => FinalizeSettlement(sessionId));
                    return;
                }
                EndSession("奖励依赖持续不可用，结算中断", true);
                return;
            }

            EventCore?.Call("BeginRewardSpawn", EventTag);
            try
            {
                if (OilRigWaves != null && OilRigWaves.IsLoaded)
                {
                    OilRigWaves.Call("FinalizeEventCrate", s.InsideBox);
                    OilRigWaves.Call("FinalizeEventCrate", s.TopBox);
                }
                if (CatRaidMe != null && CatRaidMe.IsLoaded && s.TopBox?.inventory != null)
                {
                    CatRaidMe.Call("TryInjectEventDrop", s.TopBox.inventory, "dome");
                }
            }
            finally
            {
                EventCore?.Call("EndRewardSpawn", EventTag);
            }

            UnlockEventCrate(s, s.InsideBox);
            UnlockEventCrate(s, s.TopBox);

            // Extend heli crate/debris claims to cover the full 20-min loot phase
            EventCore?.Call("ExtendLootProtection", EventTag, settings.Schedule.LootSeconds, true);

            s.Phase = SessionPhase.Looting;
            s.LootUntilRt = Time.realtimeSinceStartup + settings.Schedule.LootSeconds;
            s.LootWarned = false;
            SetCombatHooks(false);

            UpdateMapMarker(s, false);
            UpdateMemberUi(s);
            SayMembersKey(s, "Cleared");
            foreach (ulong mid in s.Members)
            {
                BasePlayer mp = BasePlayer.FindByID(mid);
                if (IsFighter(s, mp)) s.XpParticipants.Add(mid);
            }
            if (s.XpParticipants.Count > 0)
            {
                CatExperience?.Call("AwardEventXp", "dome", s.XpParticipants, false);
            }
        }

        private HackableLockedCrate SpawnEventCrate(ActiveSession s, Vector3 pos)
        {
            HackableLockedCrate crate = GameManager.server.CreateEntity(settings.CratePrefab, pos, Quaternion.identity) as HackableLockedCrate;
            if (crate == null) return null;

            crate.enableSaving = false;
            crate.shouldDecay = false;
            crate.shouldParent = false;
            crate.minSecondsBetweenRefresh = 0f;
            crate.maxSecondsBetweenRefresh = 0f;
            crate.OwnerID = 0UL;
            crate.Spawn();

            crate.CancelInvoke(crate.SpawnLoot);
            crate.CancelInvoke(crate.HackProgress);

            using (var flags = crate.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
            {
                flags.Set(BaseEntity.Flags.Reserved1, false);
                flags.Set(BaseEntity.Flags.Reserved3, false);
                flags.Set(BaseEntity.Flags.Locked, false);
            }
            crate.isLootable = false;
            crate.SendNetworkUpdate();

            KillCrateMapMarker(crate);
            RegisterOwnedEntity(crate);
            activeCrateIds.Add(crate.net.ID.Value);

            EventCore?.Call("ProtectLoot", crate, null, settings.Schedule.IdleSeconds + settings.Schedule.LootSeconds, EventTag, s.Id, 0UL, true);
            OilRigWaves?.Call("RegisterEventCrate", crate, s.Id, "dome", null);
            return crate;
        }

        private void UnlockEventCrate(ActiveSession s, HackableLockedCrate crate)
        {
            if (crate == null || crate.IsDestroyed) return;
            crate.CancelInvoke(crate.HackProgress);
            crate.CancelInvoke(crate.SpawnLoot);

            using (var flags = crate.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
            {
                flags.Set(BaseEntity.Flags.Reserved1, false);
                flags.Set(BaseEntity.Flags.Reserved3, true);
                flags.Set(BaseEntity.Flags.Locked, false);
            }
            crate.isLootable = true;
            crate.SendNetworkUpdate();

            EventCore?.Call("ProtectLoot", crate, s.Members, settings.Schedule.LootSeconds, EventTag, s.Id, 0UL, false);
        }

        private static void KillCrateMapMarker(HackableLockedCrate crate)
        {
            if (crate == null || CrateMapMarkerField == null) return;
            BaseEntity marker = CrateMapMarkerField.GetValue(crate) as BaseEntity;
            if (marker != null && !marker.IsDestroyed) marker.Kill();
            CrateMapMarkerField.SetValue(crate, null);
        }

        private void TickAbsenceTimer(ActiveSession s, float rtNow)
        {
            if (HasPresentFighter(s))
            {
                s.AbsentUntilRt = 0f;
            }
            else if (s.AbsentUntilRt <= 0f)
            {
                s.AbsentUntilRt = rtNow + settings.Schedule.CombatAbsenceSeconds;
            }
            else if (rtNow >= s.AbsentUntilRt)
            {
                EndSession("无人离场倒计时结束", false);
            }
        }

        private bool AreAllSessionCratesEmpty(ActiveSession s)
        {
            if (!IsCrateEmptyOrGone(s.InsideBox)) return false;
            if (!IsCrateEmptyOrGone(s.TopBox)) return false;
            for (int i = 0; i < s.HeliBoxes.Count; i++)
            {
                if (!IsCrateEmptyOrGone(s.HeliBoxes[i])) return false;
            }
            return true;
        }

        private static bool IsCrateEmptyOrGone(LootContainer crate)
        {
            return crate == null || crate.IsDestroyed || crate.inventory == null || crate.inventory.itemList.Count == 0;
        }

        private void EndSession(string reason, bool cancelled)
        {
            ActiveSession s = active;
            if (s == null) return;

            SessionPhase prevPhase = s.Phase;
            active = null;
            activeHeliNetId = 0UL;
            lastEndReason = reason;
            Puts($"Session {s.Id} ended in phase {prevPhase}: {reason} (cancelled={cancelled}, members={s.Members.Count}).");

            if (!string.IsNullOrEmpty(s.MarkerId))
            {
                EventCore?.Call("RemoveMarker", s.MarkerId);
                s.MarkerId = null;
            }

            ClearAllUi();
            EventCore?.Call("ClearEventFire", EventTag);

            if (!unloading && s.Members.Count > 0)
            {
                SayMembersKey(s, PlayerEndMessageKey(reason, cancelled));
            }

            // Release OilRigWaves crate bindings & destroy event crates (corpses & debris remain naturally protected in EventCore)
            CleanupEventCrate(s, s.InsideBox, cancelled);
            CleanupEventCrate(s, s.TopBox, cancelled);
            foreach (LootContainer box in s.HeliBoxes)
            {
                SafeDestroyContainer(box);
            }

            if (s.Heli != null && !s.Heli.IsDestroyed)
            {
                s.Heli.maxCratesToSpawn = 0;
                s.Heli.Kill();
            }

            foreach (ScientistNPC npc in s.Npcs.Values)
            {
                if (npc != null && !npc.IsDestroyed) npc.Kill();
            }

            EventCore?.Call("CleanupEvent", EventTag, false);
            ownedEntities.Clear();
            activeCrateIds.Clear();
            SetCombatHooks(false);
            SetSessionHooks(false);

            ScheduleNextOpen();
        }

        private void CleanupEventCrate(ActiveSession s, HackableLockedCrate crate, bool cancelled)
        {
            if (crate == null || crate.IsDestroyed) return;
            if (cancelled) OilRigWaves?.Call("CancelEventCrate", crate, s.Id);
            else OilRigWaves?.Call("ReleaseEventCrate", crate, s.Id);
            SafeDestroyContainer(crate);
        }

        private static void SafeDestroyContainer(StorageContainer container)
        {
            if (container == null || container.IsDestroyed) return;
            if (container.inventory != null)
            {
                container.inventory.Clear();
                ItemManager.DoRemoves();
            }
            container.Kill();
        }

        private static string PlayerEndMessageKey(string reason, bool cancelled)
        {
            if (!cancelled && reason.IndexOf("取空", StringComparison.Ordinal) >= 0)
            {
                return "EndCleared";
            }
            if (!cancelled && (reason.IndexOf("时间", StringComparison.Ordinal) >= 0 || reason.IndexOf("超时", StringComparison.Ordinal) >= 0 || reason.IndexOf("倒计时", StringComparison.Ordinal) >= 0))
            {
                return "EndTimedOut";
            }
            return "EndCancelled";
        }

        #endregion

        #region Native Combat, Loot & Spawn Hooks (O(1) Early Exit)

        private object CanHackCrate(BasePlayer player, HackableLockedCrate crate)
        {
            if (active == null || crate?.net == null || !activeCrateIds.Contains(crate.net.ID.Value)) return null;

            if (active.Phase == SessionPhase.Waiting && ReferenceEquals(crate, active.InsideBox))
            {
                if (IsRealAlivePlayer(player)
                    && FlatDistance(player.transform.position, eventCenter) <= settings.Layout.Radius
                    && Time.realtimeSinceStartup < active.OpenUntilRt)
                {
                    if (!AreDependenciesReady(true))
                    {
                        SendReply(player, Msg(player, "DepsNotReady"));
                        return false;
                    }
                    ClaimSession(active, player);
                }
            }

            return false;
        }

        private object CanEntityTakeDamage(BaseEntity victim, HitInfo hit)
        {
            if (active == null || victim == null || hit == null) return null;
            return EvaluateDamage(victim, hit);
        }

        private object OnEntityTakeDamage(BaseCombatEntity victim, HitInfo hit)
        {
            if (active == null || victim == null || hit == null) return null;
            if (EvaluateDamage(victim, hit) == false)
            {
                hit.damageTypes.Clear();
                hit.DidHit = false;
                hit.DoHitEffects = false;
                return true;
            }
            return null;
        }

        private bool? EvaluateDamage(BaseEntity victim, HitInfo hit)
        {
            ActiveSession s = active;
            if (s == null) return null;

            if (IsOurEntity(victim))
            {
                ulong vid = victim.net?.ID.Value ?? 0UL;
                bool isHeli = vid == activeHeliNetId;
                bool isNpc = s.Npcs.ContainsKey(vid);

                if (!isHeli && !isNpc) return false;
                if (s.Phase != SessionPhase.Helicopter && s.Phase != SessionPhase.Scientists) return false;

                BasePlayer attacker = hit.InitiatorPlayer;
                if (isHeli && !s.HeliDefeated && attacker == null && s.LastValidHeliAttacker != 0UL
                    && (ReferenceEquals(hit.Initiator, victim) || IsHeliInternalGenericDamage(hit)))
                {
                    // Weakspot destruction / native internal Generic hull damage callback
                    return true;
                }

                if (!IsFighter(s, attacker)) return false;
                s.XpParticipants.Add(attacker.userID);
                if (isHeli) s.LastValidHeliAttacker = attacker.userID;
                return true;
            }

            if (!IsOurDamageSource(hit)) return null;

            if (s.Phase != SessionPhase.Helicopter && s.Phase != SessionPhase.Scientists) return false;

            if (victim is BasePlayer player)
            {
                return IsFighter(s, player);
            }

            if (victim is BaseVehicle vehicle)
            {
                return vehicle.OwnerID != 0
                    && s.Members.Contains(vehicle.OwnerID)
                    && FlatDistance(vehicle.transform.position, eventCenter) <= settings.Layout.Radius;
            }

            return false;
        }

        private object OnPatrolHelicopterKill(PatrolHelicopter heli, HitInfo info)
        {
            if (active == null || heli?.net == null || heli.net.ID.Value != activeHeliNetId) return null;

            ActiveSession s = active;
            if (s.HeliDefeated || s.Phase != SessionPhase.Helicopter) return true;

            bool validKill = false;
            if (info != null)
            {
                BasePlayer attacker = info.InitiatorPlayer;
                if (attacker != null && !attacker.IsNpc)
                {
                    validKill = IsFighter(s, attacker);
                }
                else if (s.LastValidHeliAttacker != 0UL
                    && (ReferenceEquals(info.Initiator, heli) || IsHeliInternalGenericDamage(info)))
                {
                    validKill = true;
                }
            }
            if (!validKill) return true;

            DetonateDomeHelicopter(s, heli, info);
            return true;
        }

        private void DetonateDomeHelicopter(ActiveSession s, PatrolHelicopter heli, HitInfo info)
        {
            if (s == null || s.HeliDefeated) return;
            s.HeliDefeated = true;

            if (s.HeliAi != null)
            {
                s.HeliAi.leftGun?.ClearTarget();
                s.HeliAi.rightGun?.ClearTarget();
            }

            spawningRewards = true;
            EventCore?.Call("BeginRewardSpawn", EventTag);

            string sessionId = s.Id;
            try
            {
                if (heli != null && !heli.IsDestroyed)
                {
                    HitInfo killInfo = info ?? new HitInfo(null, heli, Rust.DamageType.Generic, heli.MaxHealth(), heli.transform.position);
                    heli.Die(killInfo);
                }
            }
            finally
            {
                NextTick(() =>
                {
                    spawningRewards = false;
                    EventCore?.Call("EndRewardSpawn", EventTag);
                    if (active != null && active.Id == sessionId && active.Phase == SessionPhase.Helicopter)
                    {
                        StartScientistsPhase(active);
                    }
                });
            }
        }

        private static bool IsHeliInternalGenericDamage(HitInfo hit)
        {
            return hit != null
                && hit.Initiator == null
                && hit.InitiatorPlayer == null
                && hit.Weapon == null
                && hit.WeaponPrefab == null
                && !hit.UseProtection
                && hit.damageTypes != null
                && hit.damageTypes.GetMajorityDamageType() == Rust.DamageType.Generic;
        }

        private static void UnlockAndExtinguishCrate(LootContainer crate)
        {
            if (crate == null || crate.IsDestroyed) return;
            if (crate is LockedByEntCrate locked) locked.SetLockingEnt(null);
            if (crate.children != null && crate.children.Count > 0)
            {
                for (int i = crate.children.Count - 1; i >= 0; i--)
                {
                    if (crate.children[i] is FireBall fire && !fire.IsDestroyed)
                    {
                        fire.Kill();
                    }
                }
            }
            using (var flags = crate.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
            {
                flags.Set(BaseEntity.Flags.OnFire, false);
                flags.Set(BaseEntity.Flags.Locked, false);
            }
            crate.isLootable = true;
            crate.SendNetworkUpdateImmediate();
        }

        private void OnEntityDeath(PatrolHelicopter heli, HitInfo info)
        {
            if (active == null || heli?.net == null || heli.net.ID.Value != activeHeliNetId) return;
            if (active.HeliDefeated) return;

            ActiveSession s = active;
            s.HeliDefeated = true;
            spawningRewards = true;
            EventCore?.Call("BeginRewardSpawn", EventTag);

            string sessionId = s.Id;
            NextTick(() =>
            {
                spawningRewards = false;
                EventCore?.Call("EndRewardSpawn", EventTag);
                if (active != null && active.Id == sessionId && active.Phase == SessionPhase.Helicopter)
                {
                    StartScientistsPhase(active);
                }
            });
        }

        private void OnEntityDeath(ScientistNPC npc, HitInfo info)
        {
            if (active == null || npc?.net == null) return;
            ulong id = npc.net.ID.Value;
            if (!active.Npcs.ContainsKey(id)) return;

            active.DefeatedNpcs.Add(id);
            UpdateMemberUi(active);
            UpdateMapMarker(active, false);

            if (active.Phase == SessionPhase.Scientists && active.DefeatedNpcs.Count >= active.Npcs.Count)
            {
                BeginSettlement(active);
            }
        }

        private void OnEntitySpawned(BaseEntity entity)
        {
            if (!spawningRewards || active == null || entity == null) return;

            ActiveSession s = active;
            if (entity is LootContainer crate)
            {
                string shortName = crate.ShortPrefabName ?? string.Empty;
                if (shortName.IndexOf("heli_crate", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    crate.OwnerID = 0UL;
                    crate.minSecondsBetweenRefresh = 0f;
                    crate.maxSecondsBetweenRefresh = 0f;
                    crate.CancelInvoke(crate.SpawnLoot);

                    if (crate is LockedByEntCrate locked) locked.SetLockingEnt(null);
                    using (var flags = crate.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
                    {
                        flags.Set(BaseEntity.Flags.OnFire, false);
                        flags.Set(BaseEntity.Flags.Locked, false);
                    }
                    crate.isLootable = true;
                    crate.SendNetworkUpdate();
                    NextTick(() => UnlockAndExtinguishCrate(crate));

                    s.HeliBoxes.Add(crate);
                    if (crate.net != null) activeCrateIds.Add(crate.net.ID.Value);
                    EventCore?.Call("ProtectLoot", crate, s.Members, settings.Schedule.IdleSeconds + settings.Schedule.LootSeconds, EventTag, s.Id, 0UL, false);
                }
            }
            else if (entity is HelicopterDebris debris)
            {
                debris.OwnerID = 0UL;
                debris.OnCooledDown();
                EventCore?.Call("ProtectLoot", debris, s.Members, settings.Schedule.PostFinishLootProtectSeconds, EventTag, s.Id, 0UL, false);
            }
            else if (entity is FireBall fire)
            {
                fire.Invoke(fire.Extinguish, 0.5f);
            }
        }

        private void OnCorpsePopulate(NPCPlayer npc, NPCPlayerCorpse corpse)
        {
            if (active == null || npc?.net == null || corpse?.net == null) return;
            if (!active.Npcs.ContainsKey(npc.net.ID.Value)) return;

            corpse.OwnerID = 0UL;
            EventCore?.Call("ProtectLoot", corpse, active.Members, settings.Schedule.PostFinishLootProtectSeconds, EventTag, active.Id, 0UL, false);
        }

        private void OnEntityKill(BaseNetworkable entity)
        {
            if (ownedEntities.Count == 0 && activeCrateIds.Count == 0) return;
            if (entity?.net == null) return;
            ulong id = entity.net.ID.Value;
            ownedEntities.Remove(id);
            activeCrateIds.Remove(id);
        }

        private object CanHelicopterTarget(PatrolHelicopterAI ai, BasePlayer player)
        {
            if (activeHeliNetId == 0UL || ai?.helicopterBase?.net == null || ai.helicopterBase.net.ID.Value != activeHeliNetId) return null;
            return active != null && !active.HeliDefeated && !ai.IsDead && IsFighter(active, player) ? null : (object)false;
        }

        private object CanHelicopterStrafeTarget(PatrolHelicopterAI ai, BasePlayer player)
        {
            return CanHelicopterTarget(ai, player);
        }

        private object OnHelicopterTarget(HelicopterTurret turret, BaseCombatEntity target)
        {
            if (activeHeliNetId == 0UL || turret?._heliAI?.helicopterBase?.net == null || turret._heliAI.helicopterBase.net.ID.Value != activeHeliNetId) return null;
            return active != null && !active.HeliDefeated && !turret._heliAI.IsDead && IsFighter(active, target as BasePlayer) ? null : (object)true;
        }

        private object OnNpcTarget(NPCPlayer npc, BaseEntity target)
        {
            if (active == null || npc?.net == null || !active.Npcs.ContainsKey(npc.net.ID.Value)) return null;
            return active.Phase == SessionPhase.Scientists && IsFighter(active, target as BasePlayer) ? null : (object)true;
        }

        private object ShouldBLPopulate_Container(ulong id)
        {
            return activeCrateIds.Contains(id) ? (object)false : null;
        }

        #endregion

        #region Map Marker, CUI HUD & Helpers

        private void UpdateMapMarker(ActiveSession s, bool forceRecreate)
        {
            if (s == null) return;
            s.LastMarkerAt = Time.realtimeSinceStartup;

            string label = settings.MarkerName + " | " + BuildStatusText(s);
            if (!forceRecreate && !string.IsNullOrEmpty(s.MarkerId) && label == s.LastMarkerLabel)
            {
                return;
            }
            s.LastMarkerLabel = label;

            if (forceRecreate && !string.IsNullOrEmpty(s.MarkerId))
            {
                EventCore?.Call("RemoveMarker", s.MarkerId);
                s.MarkerId = null;
            }

            if (!string.IsNullOrEmpty(s.MarkerId))
            {
                if (EventCore?.Call("UpdateMarker", s.MarkerId, eventCenter, label) is bool ok && ok)
                {
                    return;
                }
                s.MarkerId = null;
            }

            s.MarkerId = EventCore?.Call(
                "CreateMarker",
                EventTag,
                eventCenter,
                label,
                settings.Layout.Radius / 150f,
                settings.Marker.ColorHex,
                settings.Marker.Alpha,
                settings.Marker.OutlineHex) as string;
        }

        private void UpdateMemberUi(ActiveSession s)
        {
            if (!settings.Ui.Enabled || s == null || s.Members.Count == 0) return;

            foreach (ulong memberId in s.Members)
            {
                BasePlayer p = BasePlayer.FindByID(memberId);
                if (p == null || !p.IsConnected) continue;

                string text = Msg(p, "HudPrefix") + BuildStatusTextForPlayer(s, p);
                if (uiTexts.TryGetValue(memberId, out string prev) && prev == text) continue;
                uiTexts[memberId] = text;

                CuiHelper.DestroyUi(p, UiName);
                // Gruvbox After Dark event status HUD
                var container = new CuiElementContainer();
                container.Add(new CuiPanel
                {
                    Image = { Color = "0.314 0.286 0.271 1" },
                    RectTransform = { AnchorMin = settings.Ui.AnchorMin, AnchorMax = settings.Ui.AnchorMax },
                    CursorEnabled = false
                }, "Hud", UiName);
                string body = UiName + ".Body";
                container.Add(new CuiPanel
                {
                    Image = { Color = settings.Ui.BackgroundColor },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "1 1", OffsetMax = "-1 -1" }
                }, UiName, body);
                container.Add(new CuiPanel
                {
                    Image = { Color = "0.980 0.741 0.184 1" },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = "0 1", OffsetMin = "0 0", OffsetMax = "3 0" }
                }, body);
                container.Add(new CuiLabel
                {
                    Text = { Text = text, FontSize = settings.Ui.FontSize, Align = TextAnchor.MiddleCenter, Color = "0.922 0.859 0.698 1" },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1", OffsetMin = "8 0", OffsetMax = "-6 0" }
                }, body);
                CuiHelper.AddUi(p, container);
            }
        }

        private void ClearAllUi()
        {
            foreach (ulong id in new List<ulong>(uiTexts.Keys))
            {
                BasePlayer p = BasePlayer.FindByID(id);
                if (p != null && p.IsConnected) CuiHelper.DestroyUi(p, UiName);
            }
            uiTexts.Clear();
        }

        private string BuildStatusTextForPlayer(ActiveSession s, BasePlayer player)
        {
            if (s == null) return Msg(player, "HudClosed");
            float rtNow = Time.realtimeSinceStartup;

            switch (s.Phase)
            {
                case SessionPhase.Waiting:
                    return Msg(player, "HudWaiting", FormatMmSs(s.OpenUntilRt - rtNow));
                case SessionPhase.Helicopter:
                    return Msg(player, "HudHeli", AbsenceTextForPlayer(s, player, rtNow));
                case SessionPhase.Scientists:
                    int rem = Math.Max(0, s.Npcs.Count - s.DefeatedNpcs.Count);
                    return Msg(player, "HudScientists", rem, AbsenceTextForPlayer(s, player, rtNow));
                case SessionPhase.Settling:
                    return Msg(player, "HudSettling");
                case SessionPhase.Looting:
                    return Msg(player, "HudLooting", FormatMmSs(s.LootUntilRt - rtNow));
                default:
                    return Msg(player, "HudEnded");
            }
        }

        private string AbsenceTextForPlayer(ActiveSession s, BasePlayer player, float rtNow)
        {
            return s.AbsentUntilRt > 0f
                ? Msg(player, "HudAbsentTimer", FormatMmSs(s.AbsentUntilRt - rtNow))
                : Msg(player, "HudAbsentPaused");
        }

        private string BuildStatusText(ActiveSession s)
        {
            if (s == null) return "未开放 / Closed / Закрыто";
            float rtNow = Time.realtimeSinceStartup;

            switch (s.Phase)
            {
                case SessionPhase.Waiting:
                    return "待认领 / Open / Захват: " + FormatMmSs(s.OpenUntilRt - rtNow);
                case SessionPhase.Helicopter:
                    return "武直·1 / Heli 1 / Верт.: 1" + AbsenceText(s, rtNow);
                case SessionPhase.Scientists:
                    int rem = Math.Max(0, s.Npcs.Count - s.DefeatedNpcs.Count);
                    return $"守军·{rem} / NPCs {rem} / Учёных: {rem}" + AbsenceText(s, rtNow);
                case SessionPhase.Settling:
                    return "解锁中 / Unlocking / Разблокировка";
                case SessionPhase.Looting:
                    return "搜刮 / Loot / Сбор: " + FormatMmSs(s.LootUntilRt - rtNow);
                default:
                    return "已结束 / Ended / Завершено";
            }
        }

        private static string AbsenceText(ActiveSession s, float rtNow)
        {
            return s.AbsentUntilRt > 0f
                ? " · 离场 / Reset / Отмена " + FormatMmSs(s.AbsentUntilRt - rtNow)
                : " · 战区内 / Active / В зоне";
        }

        private static string FormatMmSs(float seconds)
        {
            int total = Math.Max(0, Mathf.CeilToInt(seconds));
            return $"{total / 60}:{total % 60:00}";
        }

        private void RegisterOwnedEntity(BaseEntity entity)
        {
            if (entity == null || entity.IsDestroyed || entity.net == null) return;
            ownedEntities[entity.net.ID.Value] = entity;
            EventCore?.Call("RegisterEntity", entity, EventTag, 0UL, null, active?.Id);
        }

        private bool IsOurEntity(BaseEntity entity)
        {
            BaseEntity current = entity;
            for (int depth = 0; depth < 6 && current != null; depth++)
            {
                if (current.net != null && ownedEntities.ContainsKey(current.net.ID.Value)) return true;
                BaseEntity parent = current.GetParentEntity();
                if (ReferenceEquals(parent, current)) break;
                current = parent;
            }
            return false;
        }

        private bool IsOurDamageSource(HitInfo hit)
        {
            return hit != null
                && (IsOurEntityChain(hit.Initiator) || IsOurEntityChain(hit.WeaponPrefab) || IsOurEntityChain(hit.Weapon));
        }

        private bool IsOurEntityChain(BaseEntity entity)
        {
            BaseEntity current = entity;
            for (int depth = 0; depth < 6 && current != null; depth++)
            {
                if (current.net != null && ownedEntities.ContainsKey(current.net.ID.Value)) return true;
                BaseEntity next = current.creatorEntity ?? current.GetParentEntity();
                if (ReferenceEquals(next, current)) break;
                current = next;
            }
            return false;
        }

        private bool IsFighter(ActiveSession s, BasePlayer player)
        {
            if (s == null || !IsRealAlivePlayer(player)) return false;
            if (!s.Members.Contains(player.userID)) return false;
            return FlatDistance(player.transform.position, eventCenter) <= settings.Layout.Radius;
        }

        private static float FlatDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        private bool HasPresentFighter(ActiveSession s)
        {
            foreach (ulong id in s.Members)
            {
                if (IsFighter(s, BasePlayer.FindByID(id))) return true;
            }
            return false;
        }

        private static bool IsRealAlivePlayer(BasePlayer player)
        {
            return player != null
                && !player.IsNpc
                && player.userID.IsSteamId()
                && player.IsConnected
                && !player.IsDead()
                && !player.IsSleeping();
        }

        private HashSet<ulong> GetCurrentTeam(ulong ownerId)
        {
            if (EventCore?.Call("GetCurrentTeamMembers", ownerId) is HashSet<ulong> coreTeam && coreTeam.Count > 0)
            {
                return coreTeam;
            }
            var set = new HashSet<ulong> { ownerId };
            RelationshipManager.PlayerTeam team = RelationshipManager.ServerInstance?.FindPlayersTeam(ownerId);
            if (team?.members != null)
            {
                foreach (ulong id in team.members) if (id != 0) set.Add(id);
            }
            return set;
        }

        private static long NowUnix()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }

        #endregion
    }
}
