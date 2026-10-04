# 油井活动卡模块开发记录（2026-09-26）

状态：已实现可独立核验的卡身份与显式来源掉卡模块；技术编译及替身测试通过，未部署、未加载、未改真实配置/权限、未游戏内验收。野外自动来源适配已实现并通过替身验证，默认关闭；真实出生hook及运行组合仍未验收。对应已确认规则见 `docs/design/30-oilrig-wave-event.md`、`31-dome-event-draft.md`。

## 解决的问题与范围

玩家可持有、交易和储存四档一次性油井活动卡，形成简单→中等→困难→精英→精英的重复挑战入口；大铁球最终两箱提供中等卡。属于活动内容和成长经济，不以便利插件名义改变产量。本模块只增加命中箱中的一张卡，普通战利品由原生/现有 BetterLoot 负责，消费门票和刷错地点拦截由油井活动负责。

本次新增 `src/plugins/OilRigCards.cs`、`config-templates/oil-rig-cards/`、`tools/test-oil-rig-cards.py`。独立实现，没有复制上游插件代码；本地 DLL 反编译只用于核验接口。没有第三方付费依赖。

配置模板默认关闭模块、原生适配入口和测试命令。四个非零 skin 值仅为暂定本服身份，不是核验过的 Workshop 皮肤或卡面外观；上线前需确认独占身份、外观、持久化和堆叠。普通红卡或改名物品不能仅凭名称成为门票。只读GetCardSkins返回有效四档配置的独立副本，不依赖Enabled/IsReady；支持油井缓存确切专用卡标识，不把全部皮肤红卡拦截。

## 已实现的边界

完整 API 与调用顺序见 `config-templates/oil-rig-cards/README.md`。返回核验结果的注册入口必须由活动模块在扣门票前成功调用；新增箱在 Spawn 前按实体实例注册，OnEntitySpawned 后写入预约，活动胜利且普通奖励填好后再 Finalize。无来源注册的箱不发卡。军事箱10%简单，精英/原生密码箱10%中等，Dome两最终箱各10%中等，油井所有活动箱与本场原生主箱各20%对应下一档卡。来源范围由显式调用者负责，不自动扩展到武直箱或其它插件箱。

每箱首次登记生成均匀随机数，后续只用这个数；没有整场保底或总量封顶。已按野外处理的原生主箱转入油井时，沿用同一随机数将10%阈值改为20%，注册阶段不删物品；Finalize只精确移除先前本模块放入的UID，然后叠加本档对应卡。同skin的其它物品和普通战利品不删除。原卡已取走、堆叠数量变化、身份变化或生命周期证据不足时，启动注册拒绝，活动不得扣卡。预约取消恢复先前记录，不重抽、不影响原卡。

账本先写 committed 再改物品栏；中断和写失败不自动重发，需人工核查。BetterLoot把容量收紧为普通物品数时，本模块只为命中卡追加1空槽，上限48，不改变普通物品。真正无法投放时记录 `container_full_no_retry`，保存成功返回 `ok:true/committed:true/outcome:terminal_no_card` 并告警；允许活动正常解锁，但不能宣称命中卡已交付，不重抽、不补发、不重填。

同图重载或重启后旧记录作为墓碑，拒绝凭旧netID重建对象绑定，已抽箱不再抽、已生成卡不自动追回。新图依据SaveCreatedTime＋seed＋size切换账本，保留上一图审查快照；旧图ID不对新图实体执行操作。当前进程内仍需对象引用、netID、prefab、容器UID和位置匹配；对象死亡不删账本墓碑，避免同图ID复用。该保守策略意味着插件重载后旧原生箱不能直接开活动，需等其生命周期结束生成新箱，不是自动恢复开场。

## 现有能力与真实接口核验

读取仓库 AGENTS、两活动细案、29号调查记录和当前 `carbon/plugins/BetterLoot.cs`。BetterLoot存在 `OnLootSpawn(LootContainer)` 并在该钩子同步填充后返回true；自定义箱识别还有CustomLootSpawns条件。本模块不抢其hook、不Clear/SpawnLoot/重填普通奖池，Finalize必须由活动方确认普通填充已经结束；实际当前运行加载和配置未验证。

本地 `RustDedicated_Data/Managed/Assembly-CSharp.dll` 核验：

- `LootContainer` 有 `SpawnType`，此枚举不是创建者身份。
- `Spawnable.Population` 可为空，由组件初始化/存档恢复维护；其它插件也能创建同类实体或使用相同population，不能以存在组件推断原生奖励来源。
- `SpawnGroup.Spawn(int)` 在 `CreateEntity` 后创建 `SpawnPointInstance` 并赋 `parentSpawnPointUser/parentSpawnPoint/Entity`，随后调用 `Spawn`、`PostSpawnProcess` 与 `Notify`。
- `SpawnHandler` 的 `SpawnGroups/SpawnIndividuals` 为 internal 集合。即使反射读取这些集合，也只能证明当前注册到处理器，不能证明来自地图而非插件后来添加。

继续核验当前完整 `carbon/plugins/*.cs` 后，未发现已安装插件使用 SpawnGroup/SpawnPointInstance/SpawnHandler 创建奖励箱；CopyPaste 在创建粘贴实体时直接 `GameManager.server.CreateEntity` 后 `Spawn`，RaidableBases复用该创建体系。当前仅BetterLoot订阅OnLootSpawn，普通填充同步进行；其UpdateInternals初始化/重载会另在NextTick全图重填，且将容量收紧为itemList.Count。以上是当前源码证据，不是运行加载证明。

据此实现可选自动适配器，不再把假设其它插件恶意重写所有原生对象当作停工理由：

- 新箱观察出生hook中的精确原生方法：SpawnGroup.Spawn、SpawnHandler.Spawn/population TrySpawn、SaveRestore.SpawnMapEntities、CargoShip.SpawnCrate、CH47HelicopterAIController.DropCrate。其它插件类出现在调用链中则拒绝；活动预注册优先。先筛未登记候选箱再采集调用栈，没有全服每tick扫描。
- 热加载只对LootContainer做一次类型限定查询，并完整验证SpawnPointInstance实体指向、parentSpawnPointUser、SpawnInstances反向关系、spawn point子级以及地图纪念碑组归属。私有字段仅反射读取，未修改程序集；没有可证明关系的旧箱不补抽。
- SpawnGroup在Spawn之后才Notify，故出生时用同步调用链；热加载时才使用已完成的双向关系。CargoShip在Spawn之后才SetParent，不能在出生hook靠父实体猜它的来源。
- 原生普通填充结束后NextTick才叠加；若当前BetterLoot已安装，读取源码已核验的静态Initialized标志，最多等30秒。未确认不抽取、不投放。初始化前观察到的地图原生出生实例在模块准备好后处理。
- BetterLoot后续重载重填可能移除已叠加的卡，账本保持已抽取，不补发。需要转换的油井主箱必须核验精确UID仍在；缺失拒绝，不以其它同skin卡替代。

默认仍关闭，正式启用后可自动处理有上述证据的新原生军事/精英/密码箱。未知生成路径、缺失调用栈、热加载旧箱缺双向关系仍跳过；需真实游戏验证覆盖哪些地图生成路径，不宣称每一种未来版本箱都已支持。

## 技术验证

1. 真实接口编译：用 `/tmp/dotnet-portablemini/dotnet`、本地原始 `RustDedicated_Data/Managed` 和 `carbon/managed` DLL 编译 `OilRigCards.cs`，**0错误**。临时工程 `/tmp/oil-cards-build/Cards.csproj` 使用真实Assembly-CSharp，未沿用其它探针修改过的替代DLL。5条警告中4条来自大模板中的本机DLL/程序集版本引用，1条为插件依赖注入字段的编译期未赋值提示，不是游戏内运行证明；未修改真实DLL。
2. `python3 tools/test-oil-rig-cards.py --dotnet /tmp/dotnet-portablemini/dotnet`：**63项生产源码行为检查通过**。测试直接编译当前插件源文件，使用可控随机数、物品/容器、深拷贝持久化和写失败替身，不是另写一套Python状态算法。
3. 覆盖四档识别、普通红卡/错误基础物品、默认关闭、Spawn前登记、来源优先、Spawn后预约落盘、重复Finalize、重载墓碑、同图ID复用、仅删除本模块UID、原卡丢失拒绝、取消不重抽、10%→20%同随机数转换、精英产精英、无保底、Dome来源、未知来源拒绝、满箱、committed中断、写失败锁定和换图隔离。新增覆盖原生军箱/精英箱/CH47密码箱/货船箱自动路径、静态地图出生观察、未知同prefab箱和插件借用出生链拒绝、活动优先与延迟竞争、重生新实例、热重载双向关系、BetterLoot容量收紧加一槽、等待延迟初始化、重填后不重抽及UID转换拒绝。

仍未验证：真实箱UI容量和普通奖池组合、运行持久化/存档回滚窗口、真实玩家交易/堆叠、特殊皮肤外观、重载活动双方清理组合、实际Carbon出生hook调用栈及地图来源覆盖。卡模块不会替代两活动的玩法、PVE保护和游戏内验收。

## 2026-10-03 坦克/武直中等卡投放

需求已确认：武直每箱10%、坦克每箱7%，各命中一张中等卡，无整场保底。解决玩家通过坦克/武直挑战获取下一阶段油井入口的问题，属于活动内容与成长经济变更。卡身份、普通奖池和归属复用原模块；源适配为本服独立实现。

实现：OilRigCards 0.1.1增加独立EnableBossAdapter及ApplyBossCard；原生出生须对应OnDied同步链，且不在HeliChallenge/TankChallenge/DomeEvent/MobileEventCombat结算作用域；不接旧箱。HeliChallenge 0.2.8在普通/自定义填箱后追加，TankChallenge 1.1.3在原生填充结算后追加并跳过Test战斗。移动活动及大铁球不新增Boss卡抽取。野外开关生产继续false，Boss开关true。沿用持久化提交、容器满及墓碑策略，不重抽、不删除普通物品。

技术验证：85项生产源码行为检查通过，包括7%/10%概率边界、野外关闭仍可投放、重复Finalize/miss不重抽、重载墓碑、Boss来源与prefab匹配以及活动结算排除；35项实际HeliChallenge handler兼容检查通过，包括先普通填充再追加卡、精确实体及来源。三个插件均对当前Rust/Carbon DLL编译成功，保留环境原有MSB3277程序集冲突警告。check-repo仍报告其它任务原有未跟踪链接目标，本次未提交。

部署：2026-10-03约16:03，部署前源码基线与运行文件一致、RCON确认召唤武直和坦克均active=0；备份运行源码、OilRigCards配置及账本到被忽略的backups/oilcard-boss-drops-*，随后热加载。日志确认三个新版本加载；RCON确认两个挑战ready/enabled，OilRigWaves报告cardsLoaded/cardsReady=true。运行源与开发源逐字核对一致。未发测试卡、未生成测试Boss。配置和玩家账本保持运行目录，不提交。

验收边界：概率、账本和调用顺序已技术验证；真实玩家击毁Boss后的开箱、原生hook堆栈可见性及各档大批箱产量仍待实战观察，不能把加载成功写成全部游戏内验收。新规则只作用新生成箱，每N箱期望武直0.10N/坦克0.07N张，供给随刷取次数增加。异常少发需按账本人工核查，不删账本补抽。
