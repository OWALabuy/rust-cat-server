# 插件换图点位与旧档隔离排查（2026-10-22）

服主要求：油井等依赖地图位置的功能换图后必须绑定当前点位，排查所有同类机制；吃枣药丸卡房范围机制直接删除，不增加旧配置兼容或额外游戏实体。玩家问题涉及活动入口、活动内容及奖励归属，未更改正式奖池、扣费或玩家权限。

## 已确认问题与修复

| 插件/版本 | 原因 | 修复与边界 |
| --- | --- | --- |
| DomeEvent 0.2.4 | 旧 seed/size 和旧纪念碑世界坐标共同作为启动门槛，新地图有大铁球仍被拒绝 | 删除这些配置字段；绑定当前唯一原生 sphere_tank，用 transform 转换原有局部点位；成功缓存，失败5秒重试；未验收状态保留，缺点/多候选/非法几何不开放 |
| OilRigWaves 0.3.5 | 已有换图定位，但定位成功会清空 Verified/ValidatedSeats，正式模式仍被阻止；初始化失败不重试；配置保存失败后内存已发布新布局 | 保留同款模板已验收状态，重新校验当前红卡机、实际连线门、CH47停机坪和原生主箱归属；失败30秒重试且错误去重；保存失败回退模板，重试必须再次成功保存；检查全部局部点与区域尺寸为有限数 |
| ConvoyEvent 0.4.1 | 道路每场读当前场景，但持久场次/车厢/实体记录缺少档身份 | 在恢复网络ID前核对 WipeId、创建时间、seed、size；不同档或无身份记录先持久归档，再提交空的当前档状态；绑定未成功时不恢复、启动或卸载清理旧记录 |
| MobileEventCombat 0.2.5 | 重载清理前只核对实体ID/token/prefab，没有档身份 | 同上，在任何旧实体查询/删除前隔离；快照保留 SaveIdentity，避免下一次重载误判新档 |
| TankChallengeLoot 1.1.1 | 奖励归属表没有档身份，旧记录可能参与新档实体认定 | 同上，先隔离再建立容器索引；不恢复旧归属，不修改新地图实体；原随机token/权限保护保留 |
| KittyRaidExtensions 0.4.1 | 旧排队订单可在新图查询失败后走取消/退款流程 | 先核对档身份；旧公共场次关闭，未结私单/待退款转人工核对，保留历史依据，不在新档退款或建立旧区域；新场位置仍由当前 RaidableBases 回调提供 |
| MeteorShower 1.1.2 | 可选 Points.X/Z 无地图身份，可带着旧绝对坐标跨图 | 固定点需 seed/size/WipeId 全匹配，否则保留原矿种/尺寸/箱型组合，由当前地图安全选点；运行配置 Points=[]，正常随机投放行为不变 |
| ZaoPills 0.5.9 | 停用卡房范围分支和表仍在源码中 | 按服主要求删除运行分支、schema、CSV、JSON、停用规则与独占 raw_cardroom 池；不加迁移或兼容函数。保留实体 prefab、天然来源、拾取成功、ROADSIDE 及去重/持久化边界 |

车队、移动战斗、坦克奖励归属和突袭的旧记录归档在原数据文件旁的 `.map-review-*.json`。只有存在记录时才需归档；不自动删除人工核对依据。档身份在服务端初始化后读取，身份不可用或存储失败时不进行旧实体操作。共享纯数据工具为 `src/shared/MapIdentity.cs`，由 `tools/sync-map-identity.py` 内嵌到四个插件；不新增游戏实体。

## 排查覆盖

检查36个源码插件的配置、定位入口、初始化、持久化恢复、跨插件调用与清理链；不是只按关键字作完成判定。

| 范围 | 具体结论 |
| --- | --- |
| 上述8个修改插件 | 见问题表与生产方法测试；部署/游戏内验收分开记录 |
| OilRigCards、OilRigSpawnRestore、OilRigLootHookBridge | 卡片记录已有创建时间/seed/size 身份；原生主箱必须与当前地图纪念碑、SpawnGroup、SpawnPoint 双向关联。修复插件从当前纪念碑和原生生成点恢复成员关系，不保存旧地图点位 |
| ArmoredTrainEvent | 先核对创建时间/seed/size 再认领实体；轨道取当前 TerrainPath.Rails/当前地表 TrainTrackSpline，车上点位为车体局部坐标 |
| TankChallenge、HeliChallenge、PortableMini、MobileEventRewards | 坦克以存档创建时间隔离；武直/便携飞机以原生 WipeId 隔离；移动奖励以创建时间/seed/size 隔离。生成/放置点来自当前玩家/道路/实体，没有纪念碑旧绝对坐标入口 |
| PublicUtilities、PlantLink、PlantAura、TcBatchUpgrade、MainInventorySort | 公用水箱从当前实体重建索引并跟踪生灭；种植/升级/整理只操作当前对象和临时会话。没有持久地图点位模板；PlantAura 为历史实现，未重新启用 |
| WipeTitles、NightVote、NightGather、DailyRewards、GuessNumber、ShopRecycling、ServerMenu、ServerItemIcons、LocalLab | 无纪念碑/地图落点绑定；称号和经济记录按各自既有规则处理，不借本轮改经济/跨档权益 |
| MonumentEventSurvey、OilRigDiagnostics、PlantationSurvey、MeteorShowerAdminView、MeteorShowerTestView、MeteorShowerPrototype | 当前场景查询/管理员诊断或历史原型；调查结果不是生产绑定配置。未重新启用原型或执行生成/发奖测试 |
| 运行端 OilRigTestTools | 管理员诊断/测试工具读取当前 TerrainPath 与生成组；不是自动开场模板来源。本轮未执行生成、清理额外箱或发卡命令 |
| RaidableBases、ZoneManager、NTeleportation | 突袭位置由当前生成器/回调给扩展，KittyRequests 是当前实例内存字典；油井/大铁球用带 owner 的临时区域，持久区域数为0；传送插件开新档会清理旧位置，运行 Wipe On Upgrade Or Change=true，Dynamic Commands 为空，没有运行中的城镇固定点。未修改第三方源码或权限 |

当前 Procedural Map 的 seed=1262384793、size=4250。旧 Dome 配置仍记 seed=20260921，且部署前源码 ResolveLayout 与性能修复前相同，这是已有点位门槛问题，不是本轮性能优化改变了坐标。

## 技术验证

- 安装的 Rust/Carbon DLL 编译：8个修改插件均通过，另编译武直/坦克适配器验证联动；编译不等于游戏内验收。
- 大铁球：生产 ResolveLayout 1014项断言，含不同世界位置/旋转、同种子新档、重复/缺失纪念碑、节流重试、点位数量/有限性、验收门槛、1000次闲置轮询只扫描一次；原生命周期82项、持久化21项、科学家分帧25项通过。
- 油井：执行真实绑定与布局校验21项断言，含旋转、原生连线门/停机坪/主箱、主箱待刷新、歧义、延迟就绪、保存失败回退与重复失败后恢复、非法点位；活动637项回归通过。
- 移动战斗38项、车队20项、坦克归属68项、突袭账本14项：生产方法与真实临时文件，覆盖同种子新档、持久归档、当前档提交、重放及写入失败。原生游戏对象/回调使用替身。
- 陨石：1152项生产流程断言及7项真实文件检查通过，新增场景实际调用 BeginWave 验证当前固定点保留、同种子新档与无身份坐标走安全随机选点。
- 吃枣药丸：37项配表检查、实际C#配置校验243案例加7项不变量、催化剂实体来源/拾取/满箱/去重/失败结算与物品交付回归通过。卡房兼容函数和专用迁移测试已删除，没有用新机制替代旧机制。

尚未实际更换线上地图，也未强制玩家刷卡/开场。离线场景替身不能证明新图所有原生几何、飞行/导航和真实帧耗时；下次真实换图需执行清档指南的点位核对和玩家流程验收。

## 部署状态

源码提交 `38c9db5`，已在当前运行服热加载上述8个新版本，逐项由 Carbon 插件清单确认，运行文件与提交源码哈希一致；失败插件0、卸载插件0。部署前8份运行源码均与上一提交逐字节一致，没有覆盖运行端独立更新。备份在忽略目录 `carbon/backups/map-binding-20261022-150612/`，含8份源码、7份现有配置、相关数据、哈希清单、部署前后诊断和日志偏移。

直接清理运行配置及 last-valid-config 中已停用的卡房表/规则/独占奖池，没有添加兼容函数；实际配置逐项比较确认其他实体投放数据相同。Dome 只删掉旧 seed/size/世界坐标字段，原有局部点位、Enabled、测试开关和 Verified 不变；其余5份配置内容不变。部署前后均执行 server.save，无重启、清档、权限改动、管理员发奖或主动生成测试实体。

当前地图只读验证：

- `dome.inspect`：layout、dependencies、protection、ledger 均为 True，绑定当前唯一原生 Dome，并报告当前实例的原点和朝向；已不再被旧 seed 阻止。仍为原先 testing=True、verified=False；无人在线时不开放。
- `oilrig.status`：2个布局全部 bound/mapMatches，bindingError=null；红卡机存在且供电、门关闭、原生主箱存在且可开场、额外原生箱0、persistenceFault=False。`oilrigspawn.status` 两座油井均 Population/Crates/Linked=1，Problem=null。
- `zao.status`：ready/configValid/HarvestReady/catalystSourcesReady 均 True，核心、催化剂持久化无故障；lootRules=13，为原14条删除停用卡房规则后的预期数量。
- 移动战斗实体0，坦克奖励 ready=True，突袭 refundWork=0；四个新增存档身份全部存在且一致。车队启用并等待下一场，当前地表列车只读诊断正常。
- 陨石 ready/auditReady/storageReady=True，Idle、nodes=0、pendingRefunds=0；部署前后 nextUtc 相同，未改变排期。

新增 Carbon.Core 和服务端日志未发现编译、初始化、配置校验、地图绑定或持久化异常。部署时在线玩家0；原 hell 巡逻车队按重载维护规则结束并重新排期，没有进行玩家认领/扣费或奖励测试。两次瞬时帧率读数为31和40，不能作为性能提升证据。

本次已完成源码修复、技术回归、部署和当前地图绑定诊断；没有实际更换线上地图，换图后的实机刷卡、战斗、导航及中断恢复验收仍待下次换图执行。
