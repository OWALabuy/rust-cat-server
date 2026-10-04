# 油井活动接口核验：2026-09-26

对应 [油井活动细案](design/30-oilrig-wave-event.md) 与 [大铁球首版](design/31-dome-event-draft.md)。本记录仅为本机程序集、Carbon 钩子和离线类型编译证据；未启动或重载服务、未部署、未更改运行配置或权限、未生成运行实体，不能视作游戏内验收。只记录接口和行为摘要，不将反编译源码或服务端二进制收入仓库。

## 核验输入与复现

当前游戏程序集：`RustDedicated_Data/Managed/Assembly-CSharp.dll`，SHA-256 为 `22a20500e30ebebd9c648bcac199cd7bc5e37af524b0b64cf9a4c74eb857d01b`。

当前 Carbon 钩子程序集：`carbon/managed/hooks/Carbon.Hooks.Oxide.dll`，SHA-256 为 `028d8ee801937d97447a71a459684281cd44653b59416fd6968b63fe097d33c0`。游戏程序集没有直接包含这些钩子的调用；钩子由 Carbon 补丁注入。文件存在及 IL 匹配不等于当前服务已启用补丁，需实机验证。

可用工具：`/tmp/dotnet-portablemini/dotnet`（SDK 8.0.425）及已有只读元数据/反编译程序 `/tmp/wipe-titles-inspect/bin/Debug/net8.0/inspect.dll`。程序集摘要与探针产物在 `/tmp/oilrig-interface-evidence/`；主线亦有 `/tmp/monument-events-inspect/`。临时目录可能清理，关键签名与时序在本记录保留。

从仓库根目录读取指定类型的命令：

```sh
/tmp/dotnet-portablemini/dotnet /tmp/wipe-titles-inspect/bin/Debug/net8.0/inspect.dll RustDedicated_Data/Managed/Assembly-CSharp.dll CardReader
/tmp/dotnet-portablemini/dotnet /tmp/wipe-titles-inspect/bin/Debug/net8.0/inspect.dll RustDedicated_Data/Managed/Assembly-CSharp.dll CardReader ServerCardSwiped
```

第二种形式输出该方法逐指令 IL，便于核对 Carbon 的注入位置。其它已核验类型：`Keycard`、`HackableLockedCrate`、`CH47HelicopterAIController`、`CH47AIBrain`、`CH47LandingZone`、`CH47ReinforcementListener`、`Item`。

## 1. 刷卡钩子及取消时序

确定的插件钩子签名：

```csharp
object OnCardSwipe(CardReader reader, Keycard keycard, BasePlayer player)
```

来源是 Carbon `Category_Electronic.Electronic_CardReader` 的补丁 `f600aa352417466f9bae957c1e96c9cd`，目标 `CardReader.ServerCardSwiped(BaseEntity.RPCMessage)`。它在当前原方法从零编号的 IL 第 64 条前调用钩子；返回任何非 `null` 值都会直接退出原方法，`null` 才继续。

到达钩子之前，原生已检查：读卡器有电、水平距离不超过 1 米、没有等待中的 `GrantCard`/`FailCard`、读卡器未处于 `Flags.On`，且读取到的实体是非空 `Keycard`。RPC 外层另有 3 米可见性检查。

**钩子在 `keycard.GetItem()`、物品归属、卡等级与耐久检查之前。** 插件必须自己检查 `GetItem()` 非空、`item.parent != null`、`item.parent.playerOwner == player`、基础物品/专用皮肤身份、正数量、合法耐久、卡和读卡器等级，以及当前场地归属、冲突和配置。不能把收到该钩子当作原生已验证卡属于该玩家。

钩子之后原生才会匹配等级与耐久，调用统计，延迟 0.5 秒 `GrantCard()`，随后 `item.LoseCondition(1f)`。所以活动卡处理无论拒绝或成功，都应返回非空，避免再走原生耐久路径；普通红卡返回 `null` 保留原流程。

可直接调用并已离线编译的接口：

```csharp
public int CardReader.accessLevel;
public void CardReader.GrantCard();
public void CardReader.CancelAccess();
public int Keycard.accessLevel { get; }
public void Item.UseItem(int amountToConsume = 1);
```

`GrantCard()` 设置 `Flags.On`、标记 IO 更新并播放许可效果；**它本身不检查供电**，所以不能在校验失败时直接调用来绕过电力前置。读卡器是否已处于 `On` 也不等同于红卡房门物理上已经关闭；独立门状态/谜题周期检查仍需场景识别。

`UseItem(1)` 原生行为是数量减一，归零则移除，否则标脏，不是扣耐久。调用后应核对实际数量/物品状态，不把“调用过”当作扣除已持久化。一次性卡开场建议先锁定纪念碑与请求、保存准备记录，再扣除正确的一张并建立场次；创建失败只按本次证据补偿一次。物品栏和数据文件不能组成天然原子事务；断电落在扣除/保存之间时须进入核查，不能盲目退款。不得在一次拒绝中先调用原生刷卡再设法恢复耐久。

## 2. 密码箱、解锁及原生增援链

确定的插件钩子签名和返回语义：

```csharp
object CanHackCrate(BasePlayer player, HackableLockedCrate crate)
void OnCrateHack(HackableLockedCrate crate)
```

`CanHackCrate` 来自 Carbon `Category_Player.Player_HackableLockedCrate`，补丁 `954adaba6d5442e896f8713397b27cb3`，在 `RPC_Hack` 的 IL 第 4 条前注入，即原生确认当前未在破解之后、统计/记录破解者/`StartHacking()` 之前。任何非 `null` 返回取消原方法。它有玩家参数，能同时承接大铁球的开始破解认领或阻止油井活动中的提前破解。

`OnCrateHack` 来自 `Category_Entity.Entity_HackableLockedCrate`，补丁 `62af5726be3647c79f98785eac099f52`，注入 `StartHacking()` 起点；返回值被 `Pop` 丢弃。**不能从 `OnCrateHack` 返回 `false` 来取消破解或原生增援。** `OnCrateHackEnd` 是完成通知，不应作为活动关卡清完的替代。

本机确定的原生触发链为：

1. `HackableLockedCrate.RPC_Hack` → `StartHacking()`。
2. `StartHacking()` 首先 `BroadcastEntityMessage("HackingStarted", 20f, 257)`，然后设置破解标志，安排每秒 `HackProgress()` 并刷新自然衰减。
3. `CH47ReinforcementListener.OnEntityMessage(BaseEntity from, string msg)` 在消息等于其 `listenString` 时调用 `Call()`。
4. `Call()` 调用公开静态 `TryCall(string resourcePath, Vector3 ourPos, float startDist)`；该方法按最近 `CH47LandingZone` 创建并设定运输机着陆点，再 `Spawn()`。

步骤 2 到 4 的代码链已确证，当前大小油井预制体上的 `listenString`、监听器对应位置及实际接收须实机核验，不能仅凭类型源码宣称已查到地图实例。

活动新增箱和本场原生主箱在战斗期间可用 `CanHackCrate` 返回非空阻止**玩家 RPC**启动；另以访问钩子/`isLootable` 兜底，不能只禁止破解按钮。活动完成采用每箱标志和访问状态解锁，不调用 `StartHacking()`，不改全服静态 `requiredHackSeconds`，因而不主动广播原生增援消息。

已离线编译的单箱控制接口：

```csharp
public bool HackableLockedCrate.IsBeingHacked();
public bool HackableLockedCrate.IsFullyHacked();
public bool HackableLockedCrate.shouldDecay;
public void HackableLockedCrate.RefreshDecay();
public void HackableLockedCrate.HackProgress();
public void HackableLockedCrate.DelayedDestroy();
// Flag_Hacking = Reserved1; Flag_FullyHacked = Reserved3
crate.CancelInvoke(crate.HackProgress);
using (var flags = crate.StartSetFlags(BaseEntity.FlagsUpdateMode.SendNetworkUpdate))
{
    flags.Set(HackableLockedCrate.Flag_Hacking, false);
    flags.Set(HackableLockedCrate.Flag_FullyHacked, true);
}
crate.isLootable = true;
```

此片段只是接口证据，不是含归属、结算与恢复的完整实现。`StartSetFlags` 是当前接口；旧 `SetFlag` 通过 Carbon 代理仍能编译但已标记弃用。

重要边界：其它插件直接调用 `StartHacking()` 不经过 `CanHackCrate`。若兼容审查发现这类调用，需要仅对本场托管箱的额外方法前置拦截，或在检测到外部冲突时安全取消；本轮未找到专门的“取消油井增援”公开钩子，不应编造它。不能全局禁用监听器或杀死其它油井的 CH47。已开始破解、已有原生投送或门已开的场地在扣卡前拒绝；接管原生主箱时保存其原有状态，取消只恢复本场修改部分，不能重填原箱或删除原箱。

## 3. CH47 的真实投送接口与 6/10 人边界

已反编译核验并离线编译：

```csharp
public void CH47HelicopterAIController.SetLandingTarget(Vector3 target);
public bool CH47HelicopterAIController.ShouldLand();
public void CH47HelicopterAIController.ClearLandingTarget();
public void CH47HelicopterAIController.SpawnPassenger(Vector3 spawnPos);
public void CH47HelicopterAIController.SpawnScientists();
public bool CH47HelicopterAIController.TryDismountOne();
public GameObjectRef CH47HelicopterAIController.dismountablePrefab;
public Vector3 CH47HelicopterAIController.landingTarget;
public static HashSet<CH47HelicopterAIController> CH47HelicopterAIController.activeScientistCH47s;
public static CH47LandingZone CH47LandingZone.GetClosest(Vector3 pos);
public float CH47LandingZone.dropoffScale;
```

`SetLandingTarget` 同时令 `shouldLand = true`、`numCrates = 0`，可避免活动运输机走普通投箱航线。应先创建实体、登记本场身份并设置场地目标，再 `Spawn()`，不要调用只返回布尔值且不返回新飞机的 `CH47ReinforcementListener.TryCall` 来猜测哪架飞机属于本场。

`ServerInit` 会在 0.25 秒后调用私有 `CheckSpawnScientists()`；有效地图边界检查通过时再延迟 2 秒调用 `SpawnScientists()`。着陆模式的默认人数是：

```text
floor((mountPoints.Count - 2) * 最近降落区.dropoffScale) + 1
```

所以不能假设每架默认恰好 6 或 10 人。`SpawnPassenger` 使用 `dismountablePrefab`，`SpawnScientist` 使用另一种 `scientistPrefab`；前者才是应检查的下机战斗人员预制体。实际 prefab 是否为重装、挂点容量以及不同类型 NPC 的导航行为必须现场确认。

可实施的专属飞机方案是：只对本场飞机取消 `CheckSpawnScientists` 和 `SpawnScientists` 的自动调度，再显式调用 6/10 次 `SpawnPassenger`。私有 `CheckSpawnScientists` 的方法句柄可通过 `BindingFlags.Instance | BindingFlags.NonPublic` 取得，并绑定成该实例的 `Action` 后传给 `CancelInvoke(Action)`；探针已编译这种写法。必须在初始化后自动检查触发前完成取消，并在版本变化或反射失败时拒绝启动。不要用 Unity 字符串版 `CancelInvoke` 冒充已取消 Facepunch 的委托调度。

`SpawnPassenger` 返回 `void`，不能只以调用次数当作投送人数。需注册实际生成实体、确认登机/父级关系、随后确认下机；记录计划、生成、登机、落地人数与身份。当前实现同时有 `HumanNPC` 挂载路径及 `BaseNPC2` 父级路径，不能只追踪单一类型。

`CH47AIBrain.LandState` 的着陆判定为距降落点水平 5 米内、高度差 3 米内、速度小于 1；满足着陆累计 1 秒后，每 0.5 秒调用一次 `TryDismountOne()`，累计 8 秒后把脑龄置为无穷以退场。这个时间窗口在理论上容纳 10 人，但不证明现有预制体有 10 个可用机位，也不证明每次下机成功。停机坪被玩家飞机堵住、落客点占用和 NPC 掉海都必须判故障而非自动胜利。

`TryDismountOne` 会解挂一个人，或解除一个 `BaseNPC2` 父级并重新启用 `RustNavMeshAgent`。未真实投送完之前不能推进下一波。波末退场可沿用 `ClearLandingTarget()` 与脑龄/原生退场逻辑；取消清理时应只处理登记的活动飞机与乘员，不能删停机坪上的玩家载具。

## 4. 离线编译结果与限制

临时探针：`/tmp/oilrig-interface-evidence/OilRigApiProbe.cs` 和 `OilRigApiProbe.csproj`。只有无入口的类型和未调用方法，编译过程没有执行插件生命周期、游戏方法或生成实体。通过当前真实程序集编译，**不是旧的 publicized/替代程序集**。

模板最初参考 `/tmp/heli-challenge-build/HeliChallenge.csproj`，但其 `Assembly-CSharp` 指向 `/tmp/heli-challenge-build/Assembly-CSharp.dll`，哈希是 `6d7a1a17cd151df22cfdce549367d61307e487db7cbbe341d7d2cc1ad347dbb5`，与当前文件不同。本探针已明确改回真实路径。不得复用旧模板的编译成功就声称验证了当前游戏私有接口。

复现命令：

```sh
/tmp/dotnet-portablemini/dotnet build /tmp/oilrig-interface-evidence/OilRigApiProbe.csproj --no-restore --nologo --verbosity quiet
```

当前离线探针编译通过。模板广泛引用依赖会产生 `MSB3246`（包含原生 DLL）和 `MSB3277`（SDK 与服务端依赖版本）告警；它验证了所列 C# 成员和可见性，不证明 Carbon 在线编译器和游戏运行时已验收。正式源码可基于这个可用工具链建立更窄的引用集并另行验证。

必须实机验证：Carbon 实际钩子加载与多插件返回顺序；普通红卡不受影响；活动卡拒绝不扣、成功仅扣一张、并发与近损坏/堆叠卡；读卡门与谜题周期；原生主箱没有额外广播增援；6/10 名真实重装登机落客、路点与停机坪冲突；普通玩家/路人/固定名单退队成员的攻击与搜刮保护；一次填箱与一次额外掉卡；生成/扣卡/保存间中断及已结算不重填。没有任何编译结果可以替代这些行为验收。
