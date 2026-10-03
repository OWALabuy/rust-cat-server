# OilRigCards 配置与接口说明

属于活动内容与成长经济：四档门票可以交易、赠送、存箱；不绑玩家。识别须同时为 `keycard_red` 和配置的专用 skin，不凭显示名称。普通红卡、其他皮肤及其他物品均不识别。消费一张、刷错位置拦截、开门和补偿由 OilRigWaves 负责，本模块不单独提供玩家入口。

模板全部关闭。`Enabled` 打开发物及注册 API；`EnableNativeAdapter` 还须单独打开才启用下述自动原生来源适配器及其注册入口；`EnableTestCommand` 另须打开才能使用 `/oilrigcard.test easy|medium|hard|elite`，且需要 `oilrigcards.test` 权限。没有管理员隐含绕过，不发权限。仅隔离测试环境使用测试命令，测试卡与正式卡识别相同，不能混入正式经济；满包拒绝，绝不丢地上。

四个 skin 数值是本服暂定身份标识，**不是已核验 Workshop 作品，也不承诺显示特殊卡面**。名称显示档次；真实外观、与现有皮肤冲突、存档、堆叠、可交易性须游戏内核验。上线后改 skin 会改变旧卡识别，必须另做迁移决定。

## API 契约

通过 `OilRigCards.Call(...)` 调用：

| API | 返回值／要求 |
| --- | --- |
| `IsReady()` | bool；初始化成功、账本可用且 Enabled 才 true |
| `GetCardSkins()` | `Dictionary<string,ulong>` 四档配置副本或null；仅四key齐全且四个非零独立值时返回；不依赖Enabled/IsReady，供活动缓存模块卸载时的确切特殊卡标识，不能扩大成所有非零skin |
| `IdentifyCard(Item)` | `easy/medium/hard/elite` 或 null；即使 Enabled 关闭仍可识别，调用方据此拒绝不应转成普通卡 |
| `CreateCard(string tier)` | 新的一张 Item 或 null；Enabled 关闭返回 null，不自动给玩家／投地；调用者负责容器交付失败和 Remove |
| `RegisterEventCrate(LootContainer crate, string eventId, string source, string difficulty)` | `Dictionary<string,object>`，`ok` bool、`error` string；source 只允许 `oilrig/dome`；oilrig 必须四档之一；dome 建议 difficulty=null |
| `RegisterNativeCrate(LootContainer crate, string source)` | 同上；source 只允许 `wild_military/wild_elite/wild_locked`；**调用者负责确证原生来源** |
| `FinalizeEventCrate(LootContainer crate)` | 同上；所有来源通用，普通奖励填充完成后调用；建议活动胜利、仍锁箱时调用 |
| `CancelEventCrate(LootContainer crate, string eventId)` | 同上；Finalize 前取消注册。已有野外箱恢复此前记录，不动原卡；新箱留取消墓碑 |
| `ReleaseEventCrate(LootContainer crate, string eventId)` | 同上；未Finalize时同Cancel，已Finalize只释放对象引用，不回收已发卡、不清墓碑 |

新增箱必须 `CreateEntity → RegisterEventCrate(实体实例) → Spawn → 普通奖池完成 → Finalize`，可以在胜利时才Finalize。禁止先Finalize再调用SpawnLoot／BetterLoot重填。本模块不订阅OnLootSpawn，不返回hook覆盖原奖池。没有全局生成作用域，实例注册不会把别的插件同帧生成箱纳入活动。Finalize正常miss/delivered返回ok=true；命中时若 BetterLoot 将容量收紧到普通物品数，则仅追加1个空槽（上限48），不改普通物品。真正无法投放时保存终态后返回 `{ok:true,error:"container_full_no_retry",committed:true,outcome:"terminal_no_card"}`，模块告警、活动仍可正常解锁；机会已经消费，不補发，不重造奖池或重试生成箱。账本写失败仍 `ok:false`，不能当作正常胜利。重复Finalize返回同一终态。

`wild_military` 为10%简单；`wild_elite/wild_locked/dome` 为10%中等；`oilrig`每箱20%，easy→medium、medium→hard、hard/elite→elite。每命中一个箱一张，不做整场保底或数量上限。Dome调用者只能注册最终两箱，不能注册武直四箱。

## 原生主箱转换与取消

先对当前原生主箱 `RegisterEventCrate(...,"oilrig",tier)`，成功后活动才可扣门票。已注册 `wild_locked` 仅在同次插件生命周期、实体对象引用和指纹匹配时允许转换。已发野外卡须在原容器中，UID、数量1、卡身份精确一致；被取走、合并或修改则拒绝。绝不按skin批量删卡。

转换保留首次均匀随机数，将阈值10%改为20%；避免双抽、反复取消重抽。注册仅预留，不动卡；Finalize持久化提交后，精确移除此前本模块发的UID，再加对应升级卡。原箱其他相同skin卡及普通奖励不动。Finalize前Cancel恢复原记录；Finalize后取消不自动回滚。

## 生命周期、持久化和限制

数据使用运行端 `OilRigCards/ledger`，不进入仓库。地图身份为存档创建UTC时间＋seed＋size；身份不匹配先保留上一图账本再建新图，不解析旧图实体ID。账本写失败／损坏锁住发物，不能自动当空账本重抽。

当前进程内也只认已登记的确切实体实例，另校验netID、prefab、容器UID、位置。插件重载／服务重启不自动恢复对象绑定，旧记录只作为墓碑：**不重抽、不恢复发卡，也不允许凭netID转换旧箱**。同图实体ID复用，即使指纹偶然相同也拒绝；实体销毁不删墓碑，内存live引用移除。账本随本图箱数增长，旧图保留一份审查快照；生产长期容量需观测。初次从旧服启用、账本手动删除无法识别历史抽取，不能在生产中把删账本作为修复。

先持久化 committed，再移除旧卡／创建和投放新卡；在写入与游戏存档之间中断可能少发，**不能承诺跨文件与物品栏原子事务**。committed不重试补发，人工核查。底层游戏存档回滚可能恢复旧物品；需结合活动取消和运营存档策略验收。移除本模块发的卡依赖精确UID，拒绝把其他普通奖励当成补偿来源。

## 自动原生来源适配

打开 `Enabled` 和 `EnableNativeAdapter` 后，原生新军事箱、精英箱和密码箱自动登记并一次叠加卡；无需玩家命令。先排除活动预注册实例，再按候选容器prefab缩小检查，**prefab只用于确定奖品档次，不单独证明来源**。

出生hook必须观察到当前真实游戏方法的同步调用链：`SpawnGroup.Spawn`、`SpawnHandler.Spawn`／原生population的`TrySpawn`、`SaveRestore.SpawnMapEntities`、`CargoShip.SpawnCrate`、`CH47HelicopterAIController.DropCrate`。若调用链还有其它插件类，则拒绝。当前安装源码中 CopyPaste／RaidableBases 直接CreateEntity／Spawn，不进入这些已核验出生链；活动箱依靠Spawn前实例注册排除，且延迟执行前会再检查一次注册优先级。

首次启动前捕获的原生出生实例保留到初始化；热加载时只查询一次候选 LootContainer，且仅接纳完整双向来源链：实例Entity等于当前箱、parentSpawnPointUser指向组、组SpawnInstances包含实例、spawn point属于组、组属于TerrainPath登记的地图纪念碑。缺字段、缺关系或已存在账本记录都不补抽。无每tick扫描；堆栈采集仅用于首次出现、未登记的候选箱。

普通箱奖励由原生／BetterLoot填好后再叠加。当前BetterLoot初始化会在NextTick重填全图箱，适配器因此读取该插件已核验的静态 `Initialized` 状态，最多等待30秒；未确认就告警跳过，不消费随机机会。BetterLoot未安装时使用原生同步池。插件私有字段或原生调用方法改名后须重新核验，不放宽成prefab猜测。

**BetterLoot后续重载也会重填现有箱，可能清掉已经叠加的卡。** 本模块不会重抽或补发；原生主箱转换会因精确UID不在原容器而拒绝，不能以相同skin替代。运营时重载奖池插件会改变现有奖励，需要与活动收尾安排一起验证。

当前证据边界：地图重生的新实例走已核验原生链可正常抽取；同一实体普通奖励刷新、开关箱、重载不会再抽。已有账本的旧实例不凭netID恢复绑定，旧主箱开活动仍可能被保守拒绝，等待该箱自然重生；热加载时没有双向来源关系的旧箱跳过，不能靠附近纪念碑推定。运行hook堆栈可见性、所有实际地图箱生成路径和皮肤外观仍需游戏内验收；没有可见原生调用链的新型箱默认不掉卡。

## 2026-10-03 坦克／武直箱新增来源

服主确认：武直每箱10%、坦克每箱7%，均出一张中等卡。属于活动内容与成长经济变更。独立开关 `EnableBossAdapter` 默认关闭，不要求开启野外 `EnableNativeAdapter`。生产本次只开启Boss来源，野外仍关闭。

原生箱须在对应 `PatrolHelicopter.OnDied`／`BradleyAPC.OnDied` 调用链观察到出生，插件调用链拒绝；不按同prefab猜测旧箱，不给上线前箱补抽。HeliChallenge在普通／自定义奖池填完后调用 `ApplyBossCard(crate,"boss_heli")`，TankChallenge在原生结算填完后调用 `ApplyBossCard(crate,"boss_tank")`，测试战斗跳过。API返回与Finalize相同，调用者负责确证来源；要求准确对应prefab及已完成填充。Dome与移动活动不调用这个API，维持各自既有卡规则。重复调用、同图重载沿用账本的至多一次约束，容器满、存盘中断边界同上。

按每箱独立抽取，无整场保底。武直4／8／12／16箱的期望产量为0.4／0.8／1.2／1.6张，坦克每N箱为0.07N张；增加了中等油井入口供给，后续按实际战斗次数观察收益。
