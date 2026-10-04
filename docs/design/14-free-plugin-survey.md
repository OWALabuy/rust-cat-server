# 免费插件覆盖调查

调查日期：2026-09-22。依据本地 F01–F22 需求、旧服参考 R01–R18，以及作者在 uMod、Codefling 等处的发布文档。本文为选型调查；没有安装新插件、修改运行配置或作游戏内兼容性验收。排序见 [实施优先级](15-implementation-priorities.md)。

后续实施更新：分解机 F23 和第二批基础安装已完成技术加载，见 [安装记录](../pve-essentials-install.md)。以下未安装/未核验描述为调查时状态；地下城改为以后独立专项。

## 结论与证据边界

基础便利、交易、传送、保物和部分公共活动已有免费方案。值得自研的重点是自动种植光环、生产与成长的连接、本服任务和奖励规则，以及后续特色活动。不能把“有同类插件”写成“完整满足本服需求”。

- **可复用**：官方文档明确有该基础能力；仍需在本服 Carbon 版本编译和实测。
- **部分覆盖**：需要适配、补充规则或独立实现缺失部分。
- **未确认免费完整方案**：本次没有找到足够证据，不表示全网不存在。
- 免费下载不统一等于 MIT 开源。接受免费 Unlicensed 插件的使用，不自动代表可以任意复制修改其代码。计划改造时单独核对对应版本许可；优先接口集成。
- 发布页的更新、兼容标识和搜索收录日期不是本服验证结果。对新候选尚未逐一下载、编译、审计源码。

## 本地基线修正

本次只读检查 `carbon/plugins/*.cs`，有 16 个插件文件：六个基础插件、BetterLoot、QuickSort、Economics、GUIShop、ImageLibrary、Backpacks、CopyPaste、RaidableBases、KittyRaidExtensions、LocalLab。版本基线见 [仓库插件清单](../../manifests/plugins.local.json)。文件存在不能证明当前已加载、权限正确或玩法验收完成。

特别注意：

- StackManager 当前配置为 `Enabled=true`；GatherManager 当前为 `Enabled=false`。前序文档的堆叠关闭状态已经过时。此次不评估具体堆叠值是否合理。
- RaidableBases 是本地带桥接修改的版本，KittyRaidExtensions 描述和源码包含难度池、私人领地与 Economics 购买接入。应先核对、验收这些已有成果，不拿原版免费功能表否认本地扩展，也不直接用官方下载覆盖。
- BetterLoot、QuickSort 的配置继续由对应任务讨论；本文只给依赖与验收要求。

## 基础、便利与经济

| 对应需求 | 免费候选与来源 | 覆盖程度/剩余工作 | 本次建议 |
| --- | --- | --- | --- |
| PVE 与财产保护 | 已有 TruePVE、PreventLooting、ZoneManager、AdminLogger、RemoverTool、BetterChat；见 [基础安装记录](../pve-setup.md) | 基础已安装记录；双普通账号互动仍需验收，活动伤害例外另外配置 | 复用，不换整套 |
| R01 经济与商店回收 | [Economics](https://umod.org/plugins/economics)、[GUI Shop](https://umod.org/plugins/gui-shop)，本地已有 | 账户 API 与商品买卖可复用；GUIShop 依赖 ImageLibrary。品质识别、特殊物品回收及价格体系仍需设计 | 保留一套主货币，先配置少量商品；不要仅为某个候选再引入第二套积分 |
| F16 堆叠 | 本地 Carbon StackManager 已启用 | 基础堆叠不必另装插件；特殊物品、基因、药剂身份及拆堆需验收 | 配置与验证 |
| F02 整理，F03 模板 | [Quick Sort](https://umod.org/plugins/quick-sort)，本地已有 | 有分类放入、全部取出、自动搜刮和界面开关；文档不足以证明双向六模式、面板内折叠和工业 JSON 导入导出完整覆盖 | 先用现成功能，再逐项补缺；不要重写所有搬运逻辑 |
| 掉落表 | [Better Loot](https://umod.org/plugins/better-loot)，本地已有 | 掉落表可复用；不是事件归属系统，不能重复填充自定义活动箱 | 延续既有配置任务，与活动奖励明确分工 |
| F07 大背包 | [Backpacks](https://umod.org/plugins/backpacks)，本地已有 | 多页容量与死亡保留可配置；“多两页”的基础容量需确定。地下城所得即使放入此背包也不能绕过风险 | 配置和联调，无需重写背包 |
| F08 全服死亡保物 | [Restore Upon Death](https://umod.org/plugins/restore-upon-death) | 保存死亡物品、从尸体移除后复活恢复；可按容器配置损失。没有证明能直接按地下城物品来源选择性保留，也不提供本服经验扣除规则 | 普通世界候选；地下城必须单独接管/适配，先验证可协调性 |
| F20/F21 标点与回家 | [NTeleportation](https://umod.org/plugins/nteleportation) | 有 home 与 `nteleportation.tpmarker` 权限；开发接口列有取消传送的 `CanTeleport`。标点路径是否同样受所有拦截约束仍需源码和游戏核验 | 一套插件满足两类基础能力；回家向所有人开放资格，标点单独权限，地下城禁用 |
| F01 显示、介绍、公告 | [Info Panel](https://umod.org/plugins/info-panel)、[Server Info](https://umod.org/plugins/server-info)、[GUI Announcements](https://umod.org/plugins/gui-announcements) | 分别覆盖 HUD、说明页面、公告。说明页不等于能执行操作的完整命令面板，三者也不自动成为统一门户 | 可挑选复用；若最终统一门户更省维护，则自研轻量入口，不先堆三个重叠 UI |
| F11 中英国际化 | 多个候选有 lang 资源；采用各插件语言机制 | 配置正文、商品名和动态面板不一定跟随语言自动切换；需要逐项补译验证 | 从首个交付开始，作为每项完成条件，不单独最后补做 |
| R02 日夜倍率 | [Gather Control](https://umod.org/plugins/gather-control)；备选 [Day/Night Gather](https://umod.org/plugins/daynight-gather) | 前者支持日夜、权限及多种采集类别；后者依赖 Gather Manager 并会覆盖其部分设置。不能假设依赖可直接替换成 Carbon 同名模块 | 先确定倍率作用域；同一产出只由一套逻辑控制，避免模块、技能、夜间重复乘算 |
| R17 投票跳夜 | [Skip Night Vote](https://umod.org/plugins/skip-night-vote) | 投票与时间切换可复用；最低夜长、倍率提示和与作物时间的联动需验证 | 低成本候选；白天 1 倍/夜晚 10 倍仍是旧服参考，未批准照搬 |
| R14 随身飞机 | [Spawn Heli](https://umod.org/plugins/spawn-heli)，官方页面标注 Apache-2.0 | 现行版本支持 Minicopter 召唤、自动上机、燃料与无冷却权限等；未确认最后乘客下机 30 秒自动收起、跨次恢复容器内容/皮肤及清档后仅首召赠油 | 可复用玩家载具基础，按[已确认首版需求](18-portable-minicopter.md)补持久化与收起；不要与敌方武直事件混同，也不要让每次召唤重新发油 |

## 农业、成长、任务与回访

| 对应需求 | 免费候选与来源 | 覆盖程度/剩余工作 | 本次建议 |
| --- | --- | --- | --- |
| F10 种植光环 | [Farm Tools](https://umod.org/plugins/farm-tools)，MIT | 有目标盆批量收获、种植、取克隆与基因查看命令；没有文档证明持续自动光环、手持物优先、成功种植重置停机计时 | 优先技术试验，参考/复用许可允许的部分；光环缺失逻辑独立开发。可作临时减负工具，但不能据此把 F10 标成完成 |
| R12 品质作物、加工回收 | 本次未确认免费完整同类；找到的 [Ganja](https://codefling.com/plugins/ganja) 为付费商品 | 不能据名称确认就是旧服同一版本。原版作物＋现有商店可先建立普通生产收入，但不含自定义品质和加工 | 先一条生产链；weed 主题、品质算法与加工载体待定 |
| F09 经验技能 | [XPerience](https://umod.org/plugins/xperience)、[ZLevels Remastered](https://umod.org/plugins/zlevels-remastered) | 前者有等级、属性、技能、UI 与 API；后者偏五类采集/制作成长。均不等于本服改良商业技能树，XPerience 页面中的部分能力属于额外依赖/Addon | 用作候选和机制参考；先做本服最小经验与成长能力，不同时运行多套重复成长系统 |
| R13 永久生命成长药 | XPerience 有提高生命相关属性；[Tea Modifiers](https://umod.org/plugins/tea-modifiers) 调整茶效果 | 未确认能直接满足“可交易/赠送的永久成长药、死亡重启仍保留、极高生命”等组合 | 高优先级专项原型；原生最大生命、额外护盾、客户端显示必须分辨清楚 |
| F14 特殊材料制药、临时伤害药 | [Tea Modifiers](https://umod.org/plugins/tea-modifiers) 部分覆盖 | 可调整现有茶的效果与时长，作者 2026 年列表已有多种便利效果，不能继续只按旧的几种茶理解。未证明覆盖自定义近远程伤害、独立配方及材料链 | 原版效果尽量复用；自研特殊物品、伤害计算和制作流程 |
| F06 在线三档（原 30/60/120，最新 30/60/90） | [Absolut Gifts](https://umod.org/plugins/absolut-gifts)、[Playtime Tracker](https://umod.org/plugins/playtime-tracker) | 前者有按分钟解锁礼包、依赖 ImageLibrary；重置以首次连接后的配置时段计算，不能直接当作自然日。后者有在线计时与货币奖励，不等于三级日奖励 | 两者选型比较，最新节点与奖励以[日常细案](20-daily-playtime-and-draw.md)为准；避免多个计时器各发一份 |
| F06 累计登录、F12 八小时离线维护 | 未确认精确匹配的免费完整组合 | 找到的 [Playtime Rewards](https://game4freak.io/resources/playtime-rewards.262/) 是付费，且离线功能描述为达到阈值的回归奖金，不等于最多八小时累积资源 | 共享领奖账本，独立实现本服累计登录与离线结算；不把矿机离线产出自动纳入 |
| F13 任务 | [Quests](https://umod.org/plugins/quests) | 有 GUI、搜刮/采集/击杀/制作/运送五类任务；NPC 运送需 HumanNPC。自研光环、品质订单和地下城撤离等事件未确认可直接监听 | 普通引导可配置，特色任务接适配器或做小型任务模块，不先造全能任务编辑器 |
| F05 上线抽奖与在线得次数 | [Rust Lottery](https://umod.org/plugins/rust-lottery) 是免费同类，但不匹配 | 它主要是押货币/积分抽数字；不是本服上线机会、在线次数、物品池与保底流程 | 不为套现成插件改变需求；奖池确定后自研薄层，与在线奖励共用结算 |
| F22 聊天猜 1～10 | [Guess The Number](https://umod.org/plugins/guess-the-number) | 有区间、自动活动、奖励与语言资源；默认 `/guess` 命令。直接聊天数字、区间随机调度和首个正确者只结算一次需逐项核验 | 很适合早期低成本添加；支持 Economics/物品，不必安装商业 SkillTree 或 Battlepass |
| F15 电脑台显卡挖矿 | 未确认满足本服简化要求的免费完整方案 | Boss 掉卡、拆装、设备持久化与收益守恒需自研/适配。不是现实挖矿 | 等 Boss 和材料消耗有着落后做；首版避免随机属性、耐久词条扩张 |

## 战斗活动与复杂特色

| 对应需求/参考 | 免费候选与来源 | 覆盖程度/剩余工作 | 本次建议 |
| --- | --- | --- | --- |
| R03 NPC 基地 | [Raidable Bases](https://umod.org/plugins/raidable-bases)＋CopyPaste，本地已有修改与扩展 | 官方免费版与付费版有明确差异：免费为一种 normal 难度，不含部分购买、多难度等功能。本地扩展另算；基地模板还要自己建/选免费来源 | 优先验收本地已有一座基地、购买结算、保护与清理，保留已有成果 |
| R04 召唤敌方武直 | [Heli Control](https://umod.org/plugins/heli-control) | 有召唤、冷却/次数及战斗参数。直接 `callheli` 权限可能无限召唤，需正确选择限次权限；私人奖励、门票退款和活动隔离需补 | 适合作为较早挑战候选，不把高级管理员权限给所有玩家 |
| R05 召唤坦克 | [Respawn Bradley](https://umod.org/plugins/respawn-bradley)、[Bradley Control](https://umod.org/plugins/bradley-control) | 前者在发射场重生坦克并可接经济，后者调坦克参数；不是任意地图坐标的个人坦克寻路活动 | 如接受发射场场地，可较早交付；全地图召唤另算高复杂度 |
| 公共战利品归属 | [Loot Defender](https://umod.org/plugins/loot-defender) | 支持武直/坦克/NPC 等伤害归属锁；不等于人人独立一份奖励，也不自动计算后勤贡献 | 首个公共事件之前评估；需要与 PreventLooting、活动自身归属协调 |
| 简单公共 NPC 宝箱事件 | [Dangerous Treasures](https://umod.org/plugins/dangerous-treasures) | 有宝箱与 NPC 等事件能力；这是新候选，不是已确认 Dome/油井玩法的替代完成品 | 首版内容不足时可选一个；先检查 PVE、邻居伤害与 BetterLoot 边界 |
| R08 流星矿 | [Rain of Fire](https://umod.org/plugins/rain-of-fire) 部分覆盖 | 流星雨掉资源、可能起火；未证明是落地可镐采、C4 开壳的巨大矿体 | 视觉/活动参考；矿体分阶段玩法仍需自研，不自动采用火灾伤家 |
| R15 野外 Boss | [Npc Spawn](https://codefling.com/extensions/npc-spawn) 是免费 API 底座；[Dangerous Treasures](https://umod.org/plugins/dangerous-treasures) 可配置 NPC | API 本身不提供完整玩法。查到的 [Boss Monster](https://codefling.com/plugins/boss-monster) 为付费；未确认 Crazy Cookie/Sushi Master 的准确来源 | 先自研一个固定区域简单 Boss，再扩展复杂技能；先验证 NPC 底座与 Carbon 兼容 |
| F18 NPC 靶场 | Npc Spawn、ZoneManager；[Event Manager](https://umod.org/plugins/event-manager) 可作竞技活动框架参考 | 未确认现成免费包完整覆盖本服 NPC 计分与低分惩罚；Event Manager 还有 EMInterface、Event Statistics、Kits、Spawns Database 等依赖 | 先单场地小玩法，不为靶场直接导入整套竞技框架 |
| F04 装甲列车、R06 车队 | 查到的官方 [Armored Train](https://codefling.com/plugins/armored-train) 与 [Convoy](https://codefling.com/plugins/convoy) 均为付费 | 共同依赖免费的 Npc Spawn，不表示事件主体也免费；未确认免费完整等价品 | 后期独立实现，先验证单车/单列车停车战斗与清理 |
| R07 Dome、R09 油井波次、R18 港口多武直 | Heli Control、Npc Spawn 等仅提供组成能力 | 能生成飞机/NPC 不等于完成位置、波次、判胜与箱子解锁流程；本次未确认免费完整匹配品 | 选一个场景开发，复用已经验证的活动结算 |
| R11 RaidMe、R03 复仇 | 未确认免费完整匹配品；Raidable Bases 的“玩家抄 NPC 家”不是“NPC 抄玩家家” | NPC 攻击建筑、目标选择、离线玩家/邻居保护、失败恢复复杂 | 后置，不阻塞普通抄家玩法 |
| F17 搜打撤地下城 | ZoneManager、CopyPaste、Npc Spawn 等组成能力 | 没有确认免费完整覆盖保入场物品、本局所得掉包且能追回、禁传送、局内增益；实体复制不等于隔离副本 | 必须独立设计物品来源与对局生命周期，再做内容 |
| F19 饥荒式小丑牌 | 未确认免费 Rust 成品 | 普通彩票不等于选效果、换牌和牌型计分；原参考规则还需补全 | 独立实现短局小游戏，晚于核心生产循环 |
| F03 工业 JSON | 未确认现成完整插件 | Farm Tools 的基因文本复制只能证明其自身输出渠道，不证明工业过滤器 JSON 格式或客户端兼容 | 小型技术探针确认格式与粘贴路径，成功后再开发 UI |

## 候选采用顺序

1. 先验收已有 Backpacks、QuickSort、StackManager、Economics/GUIShop 和 RaidableBases 扩展，减少重复建设。
2. 下一批免费候选优先评估 NTeleportation、Restore Upon Death、Farm Tools；它们直接影响日常体验和后续架构。
3. 公共挑战需要时再评估 Loot Defender、Heli Control/Respawn Bradley；不必一口气全装。
4. 猜数字、介绍面板、跳夜是可较快补充的小功能；奖品、夜间倍率与权限保持待定。
5. XPerience、Quests、Absolut Gifts 先做适配评估，不因为免费就引入第二套成长、任务和计时体系。

本次付费排除证据来自作者商品页：Ganja、Boss Monster、Convoy、Armored Train，以及上述 Playtime Rewards。不采购、不使用非作者授权的镜像作为“免费方案”。其他未找到精确免费方案的功能保留后续调查空间。
