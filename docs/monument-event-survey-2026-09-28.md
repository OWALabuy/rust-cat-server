# 油井只读设施采集与候选布局绑定

2026-09-28。服主已允许在当前服务器热加载半成品测试，限制为不关服、不删除数据。本轮继续接入小油8个、大油10个箱位；先做只读采集，不开启活动、扣卡、刷箱或生成NPC。

## 工具和实际读取

新增独立自研 `src/plugins/MonumentEventSurvey.cs`，由管理员或服务端执行 `monumentevents.survey`。没有计时器、伤害钩子、Harmony补丁或实体生成／修改操作；按命令扫描纪念碑附近的设施和运输机预制体，并读取候选点做向下射线检测。每次结果单独存入运行侧 `carbon/data/MonumentEventSurvey/survey-时间.json`，不写玩家身份或背包信息，不覆盖旧快照。原生出生关联判定局部沿用本服OilRigCards的只读检查逻辑，未复制商业插件代码。

工具0.1.2使用当前原始Rust／Carbon DLL编译0错误，热加载后实际执行成功。一次紧接热更新的RCON请求超时且未产出快照；确认工具完成加载后重试只读命令成功，没有用重复生成实体来探测状态。

实际采集确认：

- 当前地图seed 20260921、size 4250。`oilrig_1.prefab`为本图大油井，`oilrig_2.prefab`为小油井；每类唯一，精确原点、旋转、WipeId存运行侧。
- 两座油井各有唯一红卡读卡器，输出经ORSwitch连接到DoorManipulator，再以targetDoor指向红卡门。未调用会自动配门或开门的函数，未凭距离猜门。
- 大油井一个原生主箱；小油井两个同类箱，其中仅一个满足完整地图出生关联：SpawnPointInstance指向实体、出生组反向包含实例、出生点与组父子关系及当前纪念碑归属全部匹配。另一个箱来源未查明，保留不动，不能把它当成可自由删除的垃圾。
- 大油停机坪dropoffScale=1、小油=0.5。实际CH47预制体为 `assets/prefabs/npc/ch47/ch47scientists.entity.prefab`，有12个挂点，下机乘员为 `scientistnpc_heavy.prefab`，类型ScientistNPC且属于HumanNPC。未生成的预制体mountable为空属预期，不能据此认定没座位；同样不能据12个声明挂点认定实际10人登机已验收。
- 18个箱位全部向下命中实际承托面，点位距表面约0.0025至0.0051米。小油多处为集装箱或舱房顶部；大油为内部平台和level6。射线通过不证明完整箱体无碰撞、玩家可达或运输机航线无障碍。

## 候选配置

首次生成 `carbon/configs/OilRigWaves.json`：保留服主提供的箱位及顺序，绑定当前地图、两座油井原点、红卡读卡器、关联门、带地图出生记录的原生主箱和降落区。额外小油箱不纳入奖励箱也不移动。

ZoneCenter／ZoneSize暂用已观察设施与箱位的包围范围加余量；Approach为停机坪外侧空域的工程候选，均未实际飞行验证。设置 `Enabled=false`、`ProtectionAndLootIntegrationVerified=false`、每布局 `Verified=false`、`ValidatedSeats=0`。12个预制挂点不填成“已验证12座”。候选布局不等于可开启活动。

单独绑定记录在运行侧OilRigWaves/binding-时间.json，记录采集快照和设施关联证据；运行配置、坐标、实体ID及快照均不加入源码仓库。

## 仍需实机验证

实际6／10人前后登机、降落和下机；箱体占位与玩家搜刮；小油额外箱自然生命周期／来源及原生增援冲突；区域和进场航线；原生谜题、扣票／退票、固定小队与已有保护插件组合。继续遵循不关服、不删数据，不把只读检查通过写成活动实战通过。

## 同轮玩法修订：先刷卡预留，再破解启动

服主明确纠正并确认：刷特殊卡只开门、消费一次并记录固定队伍与难度；20分钟内开始破解原生主箱，才生成额外奖励箱和派运输机。超时释放预留，正常放弃不退卡。战斗120分钟与战斗阶段无人20分钟从破解开战开始，胜利后20分钟搜刮另算。

本机DLL只读核验符合这个原生触发区别：CardReader.GrantCard设通电标志／标脏和成功音效，没有增援广播；HackableLockedCrate.RPC_Hack调用StartHacking，后者广播HackingStarted，CH47ReinforcementListener收到对应消息才创建运输机并指定降落区。活动须拦住托管主箱这次原生广播，避免同时派出原生与活动增援；无活动预留的普通红卡／主箱流程仍走原生。

这次修订发生在油井活动首次部署之前，没有在运行服开放过“刷卡立即派机”的旧流程。主箱、额外箱两种预制体分开配置，不能拿普通奖励箱路径匹配原生_oilrig主箱。

仓库直接检查仍有既有未暂存文档链接提示；将允许目录下当前候选文件纳入临时索引后检查201项通过，真实暂存区未变，没有为本轮修改提交或推送其他任务文件。

## 最终关闭加载核验

最新流程在首次部署前完成：205项直接生产规则、乘员循环、主箱筛选和CanHackCrate处理函数替身断言通过，真实DLL编译0错误、10警告。红卡门自动关闭不使已在房内的固定成员失去20分钟预留；激活条件不要求门保持开启。

2026-09-28 08:52首次将OilRigWaves源码热加载，先确认无旧运行源码或活动state；备份候选配置及新源码哈希到 `carbon/backups/oilrig-first-load-20260928-085237/`。日志确认加载成功，初始化耗时提示138ms，不等于完整实战通过。

初次status显示保护依赖通过、总依赖未通过。主线把私有接口反射改为同时查Public和NonPublic，以兼容当前Carbon运行时可见性，并增加逐项只读诊断；重新跑205项检查及真实DLL编译通过。重载前确认Enabled=false且运行Runs为空，备份旧源码后更新。最终RCON `oilrig.status` 确认：

- enabled=false，dependencies=true，protectionDependencies=true，patchReady=true。
- 乘员调度、纪念碑集合、出生关联、战利品刷新接口逐项可用；BetterLoot及卡模块ready。
- initialized=true，persistenceFault=false，configuredLayouts=2，verifiedLayouts=0，activeEvents=0。

因此当前只是已加载且关闭的测试版本，不能把两份布局当成已验收。运输机真实6／10投送、箱体空间和完整保护仍待实测；小油额外箱保留，开场校验将拒绝额外同类箱冲突且不扣票。没有关服、删玩家数据、开启正式活动、生成奖励或手动投送。只读采集工具保留供后续使用。

## 服主授权开放实测（9 月 28 日后续）

服主明确授权删除小油多出的箱子、发放四档卡各两张，并开启油井活动。新增 `AllowUnverifiedTesting` 独立开关，默认关闭；实测时允许绕过人工验收记录，但保留真实预制体容量、地图与布局、依赖和交易保护校验。`Verified`、`ValidatedSeats` 与保护验收记录继续保持未完成，不把开放实测写成验收通过。此开关不影响大铁球。

新增服务器控制台专用 `OilRigTestTools`，无自动执行逻辑。删箱命令绑定本次地图、额外实体、局部位置和保留主箱完整原生生成关系，并拒绝正在被搜刮的箱子；执行前记录运行目录快照。发卡调用 OilRigCards API，要求唯一在线 owner 与八个主背包空位；四档各两张标记“测试”，先记录物品 UID、逐张核实入包，已有本次记录即拒绝重复发放。玩家标识仅写运行目录。

编译针对当前服务器 DLL 成功；205 项状态／乘员／主箱识别／启动流程断言通过。依然待游戏内验证完整飞机落地、波次、PVE 保护与领取流程。

本次执行结果：只删除已核实的无原生出生关联额外箱；复查小油仅余原生主箱。四档测试卡各两张已成功交付，运行回执状态 `Delivered`。大、小油井 `Enabled=true`、`AllowUnverifiedTesting=true`，依赖／反射／补丁均正常，初始化完成、无持久化故障，启用复查时活动数为 0；两处人工验收记录仍为未验收。原生箱未因开启开关而生成增援或额外箱。备份位于运行目录 `carbon/backups/oilrig-test-release-20260928-090607/`，发卡和删箱回执位于 `carbon/data/OilRigTestTools/`。全过程未关服。

## 原生油井刷新关联核实

为定时增援版本读取当前服务器 `PuzzleReset`：两个油井均各关联一个 `generator.static_hidden` 重置组件，`GetSpawnGroups()` 分别返回大油18／小油14个生成组，生成组 Monument 指向对应油井。组件不在纪念碑子层级，旧 `respawnGroups` 字段不足以关联，不能只靠距离猜测。当前 `radiationReset=false`、`lastNormalizedRadiation=0`、配置重置间隔3900秒；未改此原生设置。

原生代码证据：`ResetTick` 设置辐射，`DoReset(bool)` 先清辐射再清理并重生生成组。新版本采用辐射状态轮询及 `DoReset` 前置清理兜底，只操作本场有实体身份记录的 NPC／运输机，不拦截或强制原生刷新。只读命令 `oilrigtest.resets` 可复核关联。

## 2026-09-29 仓库整理

一次性 `OilRigTestTools.cs` 绑定旧地图、实体和修复场次，不作为可复用插件收录；开发副本归档到忽略目录 `carbon/backups/workspace-cleanup-20260929/`。运行插件、发卡及修复回执均未修改，既有控制台命令未下线；后续维护不得将旧脚本当作新场次通用修复工具。
