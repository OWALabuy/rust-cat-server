# 大铁球事件接口核验与离线编译记录

日期：2026-09-26。范围：[大铁球首版策划](design/31-dome-event-draft.md)。**只读反编译、源码核验及 `/tmp` 离线编译已完成；未加载探针、未部署、未改运行配置、未游戏内验收。** 本记录确认可调用的接口与阻塞点，不代表实体 prefab、AI 路线、保护组合已经可用。

## 核验对象与复现

- 真实服务端程序集：`RustDedicated_Data/Managed/Assembly-CSharp.dll`，SHA-256 `22a20500e30ebebd9c648bcac199cd7bc5e37af524b0b64cf9a4c74eb857d01b`。
- 当前 Carbon 钩子程序集：`carbon/managed/hooks/Carbon.Hooks.Oxide.dll`，SHA-256 `028d8ee801937d97447a71a459684281cd44653b59416fd6968b63fe097d33c0`。
- 沿用 `/tmp/monument-events-inspect/HackableLockedCrate.cs` 的已有反编译结果；本轮其他结果及探针位于 `/tmp/dome-event-api-inspect/`。临时文件不纳入仓库。
- 反编译工具：`/tmp/dotnet-portablemini/dotnet /tmp/wipe-titles-inspect/bin/Debug/net8.0/inspect.dll <程序集> <类型名>`；追加方法名可查看原始 IL 指令序号。
- 离线构建：`/tmp/dotnet-portablemini/dotnet build /tmp/dome-event-api-inspect/DomeApiProbe.csproj --no-restore --nologo`。项目显式引用真实 Assembly-CSharp，**未引用**历史 `/tmp/heli-challenge-build/Assembly-CSharp.dll` 替代版本。

最终探针结果：**0 错误、3 警告**。三项均为 MSB3277：.NET 8 参考程序集与现有运行依赖的 `System.Collections.Immutable`、`System.Reflection.Metadata`、`System.Threading.Channels` 版本冲突；未隐藏警告。最终日志为 `build-minimal.txt`。首次使用完整历史引用列表也能构建，但有额外无效 PE 引用和过时 `SetFlag` 警告；已减少引用并改用 `StartSetFlags`，不以旧兼容方法作为推荐实现。

探针只编译不运行；其中 `CanHackCrate` 的全局返回只是验证方法签名的临时代码，**不得部署该探针**。正式实现必须只接管本活动已登记的密码箱，其他箱返回 `null`。

## 1. 开始破解：可在原生报警前拦截

确切钩子为：

```csharp
object CanHackCrate(BasePlayer player, HackableLockedCrate crate)
```

证据来自 Carbon `Category_Player.Player_HackableLockedCrate`：`Patch("CanHackCrate", ..., "HackableLockedCrate", "RPC_Hack", ...)`，补丁 ID `954adaba6d5442e896f8713397b27cb3`。Transpiler 在当前原始 `RPC_Hack` 的 **IL 指令序号 4** 前插入钩子，传入 `msg.player`、`this`；返回值非 `null` 则立即 `ret`，包括装箱后的 `false`。

当前原始 `RPC_Hack` 顺序：

1. 序号 0–3 检查 `IsBeingHacked()`，已开始则直接返回。
2. 序号 4–7 才执行 `Analytics.Azure.OnLockedCrateStarted`。
3. 序号 8–13 写入 `originalHackerPlayerId`，之后处理成就。
4. 序号 29–30 才调用 `StartHacking()`。

`StartHacking()` 首先 `BroadcastEntityMessage("HackingStarted", 20f, 257)`，随后设置 `Reserved1`、定时调用 `HackProgress()` 并刷新衰减。因此在 `CanHackCrate` 中接管并返回非空，可以阻断从原生 `HackingStarted` 广播进入报警/增援监听器的这条路径；无需先放行原生再于下一帧补救。具体场景中是否还存在其他插件或装置触发的 CH47 路径仍须实测，不能据此宣称全场没有任何增援来源。

`OnCrateHack(HackableLockedCrate)` 虽注入 `StartHacking` 开头，但返回值被标记 `Discarded=true`，实际丢弃返回；**不能用它阻止原生广播**。`OnCrateHackEnd` 同样是通知，不适合承担入口认领。

实现顺序：验证活动箱 ID 与待认领状态 → 原子锁定固定成员和场次阶段 → 自管箱状态及生成流程 → 返回非空阻断原生。故障、已有归属或重复请求同样阻断本活动箱；取消终态后不允许迟到请求再开战。原生 `OnRpcMessage` 仍先做服务器 RPC 可见性/3 米验证，业务端仍需验证玩家存在、在线、存活与活动状态。

## 2. 通关前锁定与直接解锁

真实类型已核验并通过编译的接口：

- `HackableLockedCrate.shouldDecay`、`RefreshDecay()`、`CancelInvoke(crate.HackProgress)`。
- `BaseEntity.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate)` 返回作用域，其 `Set(Flags, bool)` 可设置 `Reserved1`（正在破解）和 `Reserved3`（破解完成）。
- `crate.isLootable` 可直接读写，`SendNetworkUpdate()` 可用。

接管后不调用 `StartHacking()`。锁定阶段将 `Reserved1=true`、`Reserved3=false`、`isLootable=false`，确保不存在 `HackProgress` 定时回调；设 `shouldDecay=false` 后调用 `RefreshDecay()` 可取消本箱原生 `DelayedDestroy`。通关将 `Reserved1=false`、`Reserved3=true`、`isLootable=true`，由活动自己的 20 分钟期限收尾。顶部新箱按同一完成状态处理。不要全局改 `requiredHackSeconds` 或 `decaySeconds`，否则会影响非活动箱。

当前 `hackSeconds`、`originalHackerPlayerId`、`mapMarkerInstance` 都是 **private**。旧 publicized 编译程序集可能掩盖访问问题。最小方案不需要写前两个字段；客户端原生破解倒计时是否需额外 RPC 同步，应在实机确认，参与者状态栏使用活动真实阶段和期限，不显示一个会自动解锁的虚假倒计时。

原生 `Init()` 会根据标志设置 `isLootable`，并为未搜刮箱调用 `CreateMapMarker(120f)`；`OnItemAddedOrRemoved` 在首次取物时删除原生箱标记，箱销毁也删除该标记。本服持续显示要求不能依赖该原生标记。应控制本活动箱原生标记的创建/移除，并独立维护事件标记，避免地图出现两套。如何在当前 prefab 上最小抑制原生标记仍需实体实测。

搜刮权仍需 `CanLootEntity(BasePlayer, StorageContainer)` 等保护路径；Carbon 对 `StorageContainer.PlayerOpenLoot` 的现有钩子非空返回会阻止打开，合法领取应返回 `null` 让原始检查继续，不能用 `true` 当作强制放行。箱阶段、成员名单、取消终态必须一起验证。

## 3. 武直 10,000 血、4 箱与残骸来源

真实程序集编译通过：`PatrolHelicopter.maxCratesToSpawn = 4`、`Spawn()`、`InitializeHealth(10000f, 10000f)`、`Die(HitInfo)`。`weakspots` 在本次真实程序集为 public 数组；其元素有 `health`、`maxHealth` 等字段。**机体 10,000 血不等于已决定旋翼参数**：原生弱点摧毁会按 `MaxHealth() * healthFractionOnDestroyed` 伤害机体，须记录实测消耗，不能擅自增加弱点强度。`myAI` 则是 private，使用 `GetComponent<PatrolHelicopterAI>()` 或经核验的反射，不直接访问历史编译副本暴露的字段。

`PatrolHelicopter.OnDied(HitInfo)` 明确按以下顺序执行：

1. 生成爆炸标记与 `ServerGib.CreateGibs(...)`；
2. 按 `maxCratesToSpawn` 循环创建并 `Spawn()` 战利品箱；
3. 每箱 `Spawn()` **之后**才生成 FireBall，并向箱发送 `SetLockingEnt`；
4. 最后调用基类死亡流程。

因此恰好四箱应走本次死亡的唯一结算，不另补一套箱。击毁即时可取需要在原生附火完成后处理 `LockedByEntCrate.SetLockingEnt(null)` 并清本箱的锁定火实体；这项接口通过编译。仅在 `OnEntitySpawned` 当下解锁会被后续原生逻辑重新上锁。

残骸身份不能靠 `OwnerID` 或距离推断：`ServerGib.CreateGibs` 本体没有为每块残骸写入活动 ID/原武直 ID，也没有自动沿用玩家归属。可靠方向是在**这架已登记武直的同步死亡结算上下文**中捕获产生的箱与残骸，立即写入活动 ID、实体网络 ID 和固定成员记录；跨插件还需要显式来源交接。

本地 `HeliChallenge` 提供 `OnPatrolHelicopterKill`、同步 `Die` 上下文及 `OnEntitySpawned` 的实现参考，但其 30 秒/110 米最近距离兜底不是通用安全归属接口。相邻两架武直死亡可能串领，不能复制这个兜底作为本事件正式保证。

已核验自然生命周期：`ServerGib.ServerInit()` 调用 `Invoke(RemoveMe, 1800f)`；`HelicopterDebris.ServerInit()` 额外设热锁并于 480 秒后 `OnCooledDown()`。`OnCooledDown()` 可调用且通过编译。可采残骸热锁独立于箱火；若按击毁即时可搜刮实现，也要按已确认范围处理残骸热锁，不能只解箱。活动收尾不得删除残骸或提前清归属记录；实体自然销毁/刨完后再移除对应记录。1800 秒来自当前实现，重载重新调度等实际寿命仍需验证。

## 4. 混合科学家生成与寻路

`ScientistNPC : HumanNPC`，`HumanNPC.Brain` 的 public getter 返回 `ScientistBrain`；`BaseAIBrain.Navigator` public getter 可用。编译通过：

```csharp
GameManager.server.CreateEntity(prefab, position, Quaternion.identity) as ScientistNPC;
npc.Spawn();
npc.Brain.Navigator.SetDestination(position, BaseNavigator.NavigationSpeed.Normal);
```

`SetDestination(Vector3, NavigationSpeed, float updateInterval=0f, float navmeshSampleDistance=0f)` 返回 `bool`。其内部会检查 AI 移动/导航开关、Agent 与 NavMesh，并可能因路径不可达返回 false。`BaseAIBrain.Start()` 调用 `AddStates()`、`InitializeAI()`；不能假设 `Spawn()` 同一调用栈里 Navigator 已完成初始化，也不要为保险重复 `InitializeAI()`（ScientistBrain 中还有计数与状态初始化副作用）。应在受控下一帧核验组件与导航就绪。

探针也编译验证了 `UnityEngine.AI.NavMesh.SamplePosition`；**它不能单独证明 Rust 当前自有导航 Agent 使用的网格有效**。最终应结合 `RustNavMeshAgent`、`SetDestination` 的结果和实体实际移动判定，特别是球顶、管道、楼梯、边缘跌落。

现有 RaidableBases 源码出现重装 prefab 候选 `assets/rust.ai/agents/npcplayer/humannpc/scientist/scientistnpc_heavy.prefab`，但其自定义 NPC/Brain 不宜整段复用。普通科学家 prefab、所有候选 prefab 在当前资源中的可创建性、武器/衣物/尸体掉落与地面 8 名/顶部 4 名点位均未实测。不得把创造出实体或 `SetDestination=true` 写成完成 PVE 战斗验收。

首版必须验证：仅攻击归属成员、敌人不追出区域、顶部目标可被击杀、掉落符合普通/重装各自正常来源。坏点位、无导航或关键 NPC 消失按已确认故障取消，不能当作已清场；不通过传送无限补怪继续产物。

## 5. 地图与参与者小状态栏

已编译接口：

- `VendingMachineMapMarker.markerShopName`、`SendNetworkUpdate()`；
- `MapMarkerGenericRadius.radius/color1/color2/alpha`、`SendUpdate(bool fullUpdate=true)`；
- `CuiElementContainer`、`CuiPanel`、`CuiLabel`、`CuiHelper.AddUi(BasePlayer, ...)`、`CuiHelper.DestroyUi(BasePlayer, string)`。

现有 RaidableBases 参考点是 `UpdateMarker`、`CreateGenericMarker`、`DestroyMapMarkers`：售货机图标用于名称，generic radius 用于区域圆。只参考机制；如复制代码，依本地 NOTICE 保留 GPL-3.0-or-later 来源和许可。

本事件应使用独立标记和 UI 名称，标记属于场次，不绑定到球内箱的父子删除链；球内箱取空/消失后其他活动箱存在时，继续更新搜刮倒计时，整场结束再删。UI 只展示本场固定成员可见的当前阶段、剩余敌人和相关期限；清理、离线及重连要重建或删除相应 UI，不能泄漏旧场状态。刷新频率与地图文案没有离线运行证明。

## 6. 不能跳过的集成前置

以下是主线共享审查结论，本轮未修改相关插件：

- `HeliChallenge.OnEntityTakeDamage` 对无法识别 `SourceFlight` 的武直伤害会阻止其伤及玩家、建筑及 DecayEntity；大铁球武直必须显式识别来源，不能直接生成后假定能交战。
- 它的坠毁距离兜底可能抢认本活动箱/残骸。主线负责兼容修改，本事件需要提供明确实体来源交接及并发验证。
- `PreventLooting` 用 `OwnerID + 动态 IsFriend` 判定。只设置 OwnerID 会拒绝开场队友退队后仍合法的固定名单搜刮；必须与固定名单接口衔接，不能给整个区域关闭搜刮保护。
- 普通密码箱、召唤武直箱奖池要找唯一实际填充方，生成/注册时机避免 BetterLoot 等重复加工。主线正在实现的 OilRigCards 合同为：`RegisterEventCrate(LootContainer,string eventId,string source,string difficulty)` 在 Spawn 前登记，普通奖励填充完成后 `FinalizeEventCrate(LootContainer)` 一次加入卡；`source="dome"` 的两个最终箱分别参与既定概率。此处是接口约定，**不是本轮已编译或已运行的卡片模块证明**；卡模块完成后再核签名与顺序。

## 7. 必须进行的隔离实机验证

1. 开始破解只触发一次、两队竞态只认领一队；没有原生 HackingStarted 引发的报警/CH47，其他普通箱不受影响。客户端原生破解进度与实际锁定状态不误导，故障取消后不能重新触发。
2. Dome 实际点位、普通/重装 prefab、地面/球顶寻路和视线；归属成员在区外攻击无效、敌人不追出，所有间接伤害与载具归属保护正确。
3. 武直 10,000 机体、四箱、自然残骸，立即可取、正确现有奖励、成员离队后的固定资格；与召唤武直同场近距离同时死亡不串归属。
4. 最终两箱仅通关开放并各抽一次卡；箱取空、20 分钟到期、残骸保留、原生箱不误删，地图继续到场次结束，CUI 和聊天显示一致。
5. 在认领、武直死亡、科学家生成、填箱及结算的各中断点重载/重启，未完成战斗取消且无失败奖励，已结算不重填；残骸固定归属跨结束、删区、重载保留到实体终结。
6. 无在线玩家不生成，到期上线只开一场；阶段期限、归属存活在场暂停/返回重置50分钟、胜利20分钟和两小时排期按策划运行。

上述全部未执行。本轮交付是接口证据及可编译的最小调用面，不是可上线的活动插件。
