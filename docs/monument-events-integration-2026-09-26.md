# 油井与大铁球共享兼容施工记录

日期：2026-09-26。状态：源码调查与离线开发；未部署、未游戏内验收。玩法定案见 `design/30-oilrig-wave-event.md` 与 `design/31-dome-event-draft.md`。本记录不改变玩法，不把临时技术限制当最终玩家规则。

## 已发现的实际兼容点

| 模块 | 当前源码行为 | 新活动必须处理 |
| --- | --- | --- |
| HeliChallenge伤害 | `OnEntityTakeDamage` 遇未登记到其Flight的武直来源，会取消对玩家、建筑或DecayEntity的伤害；包括火箭/火焰识别 | 大铁球显式登记其武直和弹丸来源，只让经过确认的本场伤害绕过旧插件的“未知来源”拒绝；不全局放开武直伤害 |
| HeliChallenge掉落 | 同步结算外仍按30秒坠毁窗口、110米内最近位置兜底认领heli_crate和HelicopterDebris | 同场两类武直不能靠距离归属；新活动结算期间显式标明掉落来源，旧插件跳过这些已归属的新掉落 |
| PreventLooting | StorageContainer经`xCanLootEntity`按OwnerID、当前好友/队伍与分享表判定；没有看到活动固定名单查询入口 | 仅设置OwnerID不能保证“开场队友退队后仍有权”，后加队员也不能凭当前队伍越权；不能靠全区域绕过保护。精确活动实体的兼容方式须验证 |
| QuickSort | `QuickSortExcluded(player, entity)`任何非null结果排除，已锁容器也会被排除 | 对锁定或非本场成员明确排除；不能返回false误以为允许。普通已解锁合法搜刮仍可使用整理 |
| TruePVE | 查询`CanEntityTakeDamage(entity, info)`并接受bool覆盖 | 只覆盖已登记活动实体与确证来源。区域本身不是PVP开关，路人/建筑/环境与参与者载具规则分开 |
| BetterLoot | `OnLootSpawn`可替换容器内容，`OnCorpsePopulate`可填NPC尸体 | 普通内容保持当前责任方，只在填充完成后叠一次活动卡；不能自行再填一套原版内容，不能重载重抽 |
| ZoneManager | 已有临时区域创建、进出钩子和在区查询 | 每场独立区域；死亡/断线也重算有效留场，结束只删本场区域；残骸保护独立于区域生命周期 |

以上来自本地源码阅读，接口返回值及事件顺序仍需当前Carbon验证；加载顺序不能作为权限正确的保证。PreventLooting若需适配，先选择不复制上游源码的精确接口/补丁方式；任何直接改上游文件须另核许可及保留声明，不默认免费代码可随意修改。

## 并行所有权

- 油井代理：读卡与CH47探针、后续OilRigWaves源码及专属说明。
- 大铁球代理：破解与NPC/武直探针、后续DomeEvent源码及专属说明。
- 卡片代理：OilRigCards身份、创建、显式来源注册和一次性卡叠加，默认关闭真实发放；不同时让两活动各自实现野外掉卡。
- 主线：现有HeliChallenge兼容、保护责任、文档整合和交叉测试。原运行配置、权限、真实奖池均不改。

## 卡片接口约定

OilRigCards提供IdentifyCard(Item)、CreateCard(tier)、RegisterEventCrate(crate,eventId,source,difficulty)、FinalizeEventCrate(crate)、ReleaseEventCrate(crate,eventId)等最小接口，具体返回契约以该模块说明为准。新增箱Spawn前登记来源，普通奖励填完后Finalize一次；原生油井主箱从野外10%转本场20%必须精确处理本模块曾经插入的卡，不能按皮肤批量删玩家/原池物品。

野外适配已按原生创建调用链或地图出生组双向关联验证来源；同一预制体只能在来源已确认后用于分类。未验证实例不补抽，活动预注册优先，默认开关仍关闭。具体支持范围、BetterLoot 初始化等待与热重载边界见[卡模块开发记录](oil-rig-cards-development-2026-09-26.md)。BetterLoot 当前会把容量缩至已有物品数；命中卡时仅追加一个空槽，不覆盖普通物品，达到安全上限或拒收则记录不补发终态，不能把整场胜利锁住。

## 交叉验收门槛

1. 普通玩家＋开场队友＋后加队员＋退队的原成员，分别测试直接搜刮、QuickSort、尸体和采残骸。
2. 两类武直同时在接近位置被击落，箱数、物品、残骸和归属无串场；普通召唤武直原有行为不回退。
3. 活动敌人对区域内成员、区外成员、路人、无关载具及成员载具的机枪/火箭/溅射/火焰分别验证。
4. 同一箱子开关、重载、重新加载数据、原生主箱接管及取消不重复抽卡，不同时抽野外中等卡和本场卡。
5. 未完成战斗重载取消只退一次油井卡；已结算箱不重填。残骸留存且仍受固定名单保护，自然消失后移除记录。
6. 默认关闭的新代码不能让线上玩家获得物品或开场；离线编译只证明符号可用，不证明飞行、投送、寻路或数据持久化已通过。

## HeliChallenge 源码适配

源码版本 0.2.7（未部署）通过 `DomeEvent.OwnsDamage(HitInfo)` 仅转交确证的大铁球武直伤害，通过 `IsSpawningRewards()` 跳过大铁球同步结算中的掉落。新增只读 `EventIntegrationVersion() = 1` 与 `EventLootUsesVanilla(tier)`；大铁球首版要求 easy 档为原生奖池，沿用武直死亡时的一次原生填充，不再次填箱。若日后将召唤武直改为自定义奖池，大铁球应拒绝开场并提示兼容缺口，不能默默给另一套奖励。

当前服务器 DLL 中 `PatrolHelicopter.myAI` 是私有字段。旧源码依赖字段公开化；本次改用原生初始化同样使用的 `GetComponent<PatrolHelicopterAI>()`，避免离线编译依赖替换后的游戏 DLL。未改变 AI 状态、伤害或奖励参数。

离线复现命令：

```sh
python3 tools/compile-monument-events.py --dotnet /path/to/dotnet HeliChallenge
DOTNET=/path/to/dotnet python3 tools/test-monument-heli-compat.py
```

本次 HeliChallenge 使用当前安装的原始 Rust/Carbon DLL 编译为 0 错误、7 警告（程序集引用版本及反射注入字段）；20 项实际处理函数的替身行为检查通过，覆盖未知来源拒绝、适配失败、旧活动保护不变、大铁球同步掉落不串领及奖池只读门槛。此结果不包含服务器加载、游戏内武直飞行或 Carbon 钩子顺序验收。

## 本轮交付状态

- [OilRigCards 开发记录](oil-rig-cards-development-2026-09-26.md)：身份、野外自动来源适配、一次叠卡与 BetterLoot 容量兼容；生产源码替身行为验证 63 项通过。
- [OilRigWaves 开发记录](oil-rig-waves-development-2026-09-26.md)：四档刷卡与波次、保护、结算、取消和补偿；生产状态机与判定测试通过。
- [DomeEvent 开发记录](dome-event-development-2026-09-26.md)：定时开放、破解认领、武直/科学家、两箱结算与留存残骸保护；生产状态规则测试通过。

三模块均有默认关闭的配置模板；不提供未经游戏验证的地图点位。现有运行目录、真实配置和权限未变。本轮未部署、未启动服务、未提交或推送。各模块详列地图、AI、跨插件保护与存档中断的未验收边界；离线结果不代表可直接开放生产。

`git diff --check` 通过。直接 `python3 tools/check-repo.py` 仍会因新设计文档尚未暂存而报链接目标未跟踪；在复制的临时 Git 索引中纳入本轮文件及原有未跟踪的16号设计稿后，146项文件的仓库检查通过。真实索引保持不变，没有为通过检查暂存其他任务文件。

## 2026-09-29 提交前复核

本轮整理仅涉及仓库，不部署或修改运行服。源码真实DLL编译覆盖OilRigCards、OilRigWaves、DomeEvent、HeliChallenge与MonumentEventSurvey；行为回归分别通过73、596、82项。武直兼容测试补齐后来加入的TankChallenge适配器提取与依赖替身，继续执行当前生产处理函数，不改变生产逻辑。一次性旧场次修复工具移至忽略的运行备份目录，不随正式插件发布。完整游戏内验收仍按各部署记录追踪。
