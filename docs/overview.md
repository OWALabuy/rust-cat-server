# 小猫咪 PVE 全服总览

服务器定位：轻松、有持续成长目标的 Rust PVE 服务器（主打“温馨田园与生命科学”反差风格）。默认无玩家互伤、无抄家，所有特色玩法与 QoL 均保持合理资源成本与 PVE 权限边界。

核心玩法循环：**日常采集/种田/打野 → 交易获猫币、炼药与炉具/武器成长 → 参与免费公共活动或购买门票打高阶挑战 → 产出高阶装备、稀缺卡片与材料反哺成长**。

---

## 已上线系统导航

| 模块 | 文档 | 核心内容 |
| --- | --- | --- |
| 猫币经济与清包 | [economy.md](systems/economy.md) | `Economics` 单货币、`GUIShop` 定价与收购、`ShopRecycling` 一键清包 |
| 世界与公共活动 | [world-events.md](systems/world-events.md) | `EventCore`、大铁球、四档油井与卡片、装甲车队、装甲列车、流星雨、NPC 基地、野外常驻双首领（近战「坤」`RoamingBoss` + 远程「小老虎」`AnimalBoss`）、纪念碑常驻中立变异异兽（`MonumentBeasts`） |
| 玩家召唤挑战 | [challenges.md](systems/challenges.md) | 四档召唤武直（`HeliChallenge`）、四档召唤坦克（`TankChallenge`） |
| RaidMe 守家演习 | [raid-me.md](systems/raid-me.md) | `CatRaidMe`：T1–T4 渐进式 NPC 强拆守家挑战（防石头/洞穴/水下/空岛白嫖、30s 倒计时可撤、真实 C4/火箭破墙、邻近基地免伤、解锁密码箱必出下档门票与 M249/药材） |
| 吃枣药丸 | [zao-pills.md](systems/zao-pills.md) | 材料/器官采集、调制台合成、全部已上线药品（含 LSD/液态氧/蓝丸/华子/整根吸/502/蒙汗药/速效救心丸/百忧解/肾上腺素/含笑半步癫/加班特饮/重生药） |
| 经验与三大部技能树 | [experience-skills.md](systems/experience-skills.md) | `CatExperience` 跨档 60 级账户（1:1 猫币日限换经验、双处方药免扣）与 `CatSkillTree` 三分支 18 技能树（清档自动免费全洗） |
| 猫币特权执照局 | [privileges.md](systems/privileges.md) | `CatPrivileges`（`/vip`）：单档租用与跨档永久买断（支持同档补差价），含火箭筒 2–5 连发、`/rec`、`/rep`、秒搓、载具免油、2/3 页背包、传送升级、全屋工作台、非植物家装免电照明与尊贵爵位 |
| 装备与生产成长 | [progression.md](systems/progression.md) | `M249Forge` 十档锻造、`FurnaceProgression` 27 档炉具升级、`PlantLink` 同层种植联动、`CatIndustrialRecycler` 工业分解机、`CatInfiniteWaterBarrel` 无限储水桶、`CatIndustrialBoost` 工业传输与合成加速 |
| 自定义可回收场地 | [build-sites.md](systems/build-sites.md) | `CatBuildSites`：浮空岩台空岛、天空航母飞艇、巨岩掩体地堡与海上浮岛，支持落地预览、原生图纸自由建基、空场地回收与游戏内蓝图导出 |
| 胜利广场 · 大猫凝视碑 | [victory-plaza.md](systems/victory-plaza.md) | `VictoryPlaza`：跨档自动落成原创粗野主义方尖碑与零依赖大猫海报、碑前专属弗兰肯斯坦献花台（单花 15 / 三花各 20，每日共享 3 次，附带经验与全服礼炮通报） |
| 日常与 QoL | [daily-and-qol.md](systems/daily-and-qol.md) | 签到抽奖与限时活动、农牧订单与打烊盲盒（`/order`）、菜单转账、随身飞机、领地柜批量、清档称号、园区语录/死因播报与极客终端、路边残骸拆解（`JunkSalvage`）、猜数字、跳夜、夜晚 5 倍、公共水电 |

---

## 未来策划与运维手册

| 类别 | 文档 | 说明 |
| --- | --- | --- |
| 未来玩法 | [raid-me-v2.md](ideas/raid-me-v2.md) | RaidMe 2.0《移民前 20 分钟》肉鸽塔防重构策划：每波三选一流派构筑、跨流派融合神技、AI 导演动态反制、每 5 波 Boss 见好就收/继续贪与低实体性能预算 |
| 未来玩法 | [dungeon.md](ideas/dungeon.md) | 搜打撤 + 轻肉鸽地下城：友爱部思想感化基地与最深处「101 号猫窝」终极密室（禁传送、本局战利品死亡掉落） |
| 未来玩法 | [backlog-ideas.md](ideas/backlog-ideas.md) | 显卡挖矿、NPC 靶场、小丑牌、永久生命、离线维护、档期里程碑等轻提案 |
| 文案素材 | [copy-library.md](ideas/copy-library.md) | 小猫咪 PVE 反差梗、药品主题句与宣传原句库 |
| 运维手册 | [server-setup.md](ops/server-setup.md) | 基础第三方插件、权限基线、4250 地图与每日重启配置 |
| 运维手册 | [wipe-guide.md](ops/wipe-guide.md) | 双周清图（保留蓝图）操作步骤、数据保留清单与跨档隔离要点 |
| 运维手册 | [repository.md](ops/repository.md) | 仓库目录边界、编译测试、部署与服务器更新流程 |

---

## 当前待办与待定事项

### 现网体验与数值调优
- **经济闭环复核**：实测武直（冷却 1 分钟）与坦克（冷却 15 分钟、6–18 箱）的净收益与 M249/卡片/催化剂产出；复核清档部分保留猫币的比例与上限。
- **活动收尾调优**：大铁球补完实机布局验证并统一脱战时长配置（代码 10 分钟 vs 策划 50 分钟）。
- **限时活动中心扩展**：为 `DailyRewards` 活动中心补充活动专属抽奖池与卡片配图。

### 下一批待定案新玩法（按成熟度排序）
1. **RaidMe 2.0《移民前 20 分钟》肉鸽塔防重构**（[raid-me-v2.md](ideas/raid-me-v2.md)）：细化卡池、融合神技、AI 导演与贪心奖励曲线后分阶段实装。
2. **显卡挖矿 / 搜打撤地下城 / 档期里程碑**（[backlog-ideas.md](ideas/backlog-ideas.md)、[dungeon.md](ideas/dungeon.md)）：按服主节奏逐项立项。
