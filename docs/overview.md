# 小猫咪 PVE 全服总览

服务器定位：轻松、有持续成长目标的 Rust PVE 服务器（主打“温馨田园与生命科学”反差风格）。默认无玩家互伤、无抄家，所有特色玩法与 QoL 均保持合理资源成本与 PVE 权限边界。

核心玩法循环：**日常采集/种田/打野 → 交易获猫币、炼药与炉具/武器成长 → 参与免费公共活动或购买门票打高阶挑战 → 产出高阶装备、稀缺卡片与材料反哺成长**。

---

## 已上线系统导航

| 模块 | 文档 | 核心内容 |
| --- | --- | --- |
| 猫币经济与清包 | [economy.md](systems/economy.md) | `Economics` 单货币、`GUIShop` 定价与收购、`ShopRecycling` 一键清包 |
| 世界与公共活动 | [world-events.md](systems/world-events.md) | `EventCore`、大铁球、四档油井与卡片、装甲车队、装甲列车、流星雨、NPC 基地 |
| 玩家召唤挑战 | [challenges.md](systems/challenges.md) | 四档召唤武直（`HeliChallenge`）、四档召唤坦克（`TankChallenge`） |
| 吃枣药丸 | [zao-pills.md](systems/zao-pills.md) | 材料/器官采集、调制台合成、全部已上线药品（含 LSD/液态氧/蓝丸/华子/502/蒙汗药/重生药） |
| 装备与生产成长 | [progression.md](systems/progression.md) | `M249Forge` 十档锻造、`FurnaceProgression` 27 档炉具升级、`PlantLink` 同层种植联动 |
| 日常与 QoL | [daily-and-qol.md](systems/daily-and-qol.md) | 签到抽奖与限时活动、菜单转账、随身飞机、领地柜批量、清档称号、园区语录/死因播报与极客终端、猜数字、跳夜、夜晚 5 倍、公共水电 |

---

## 未来策划与运维手册

| 类别 | 文档 | 说明 |
| --- | --- | --- |
| 未来玩法 | [roaming-bosses.md](ideas/roaming-bosses.md) | 野外常驻近战首领（已定核心技能与血量，待定奖池与调度）与动物首领 |
| 未来玩法 | [dungeon.md](ideas/dungeon.md) | 搜打撤 + 轻肉鸽地下城：友爱部思想感化基地与最深处「101 号猫窝」终极密室（禁传送、本局战利品死亡掉落） |
| 未来玩法 | [experience-skills.md](ideas/experience-skills.md) | 跨档 60 级经验账户（1:1 猫币日限换经验、双重生药免扣）与自研三分支 18 技能树（已定稿待开发） |
| 未来玩法 | [backlog-ideas.md](ideas/backlog-ideas.md) | 权限商店、农业订单、显卡挖矿、NPC 靶场、小丑牌、永久生命、离线维护等轻提案 |
| 未来玩法 | [big-cat-monument.md](ideas/big-cat-monument.md) | 胜利广场 · 大猫凝视碑（跨档原创零下载纪念碑、三原版花自愿忠诚核验抽奖） |
| 文案素材 | [copy-library.md](ideas/copy-library.md) | 小猫咪 PVE 反差梗、药品主题句与宣传原句库 |
| 运维手册 | [server-setup.md](ops/server-setup.md) | 基础第三方插件、权限基线、4250 地图与每日重启配置 |
| 运维手册 | [wipe-guide.md](ops/wipe-guide.md) | 双周清档操作步骤、数据保留清单与跨档隔离要点 |
| 运维手册 | [repository.md](ops/repository.md) | 仓库目录边界、编译测试、部署与服务器更新流程 |

---

## 当前待办与待定事项

### 现网体验与数值调优
- **经济闭环复核**：实测武直（冷却 1 分钟）与坦克（冷却 15 分钟、9–27 箱）的净收益与 M249/卡片/催化剂产出；复核清档部分保留猫币的比例与上限。
- **油井高阶改造**：在困难/精英油井引入非科学家威胁（如甲板坦克），确定目标档位、解锁条件与总奖池。
- **活动收尾调优**：大铁球补完实机布局验证并统一脱战时长配置（代码 10 分钟 vs 策划 50 分钟）；车队/列车正式抽档权重收口；NPC 基地补齐专家/噩梦模板。
- **吃枣药丸补完**：补齐 15 张新药图标；跟进减伤药、吸血药、负面状态免疫药设计。
- **限时活动中心扩展**：为 `DailyRewards` 活动中心补充活动专属抽奖池与卡片配图。

### 下一批待定案新玩法（按成熟度排序）
1. **野外常驻首领**（[roaming-bosses.md](ideas/roaming-bosses.md)）：近战首领核心机制已定，优先拍板技能轮转优先级与完整奖池，再进入开发。
2. **猫币权限商店**（[backlog-ideas.md](ideas/backlog-ideas.md)）：明确秒搓、连射、火箭筒连发、随身分解机的权限期限、清档继承与价格。
3. **经验与自研技能树**（[experience-skills.md](ideas/experience-skills.md)）：策划已定稿，按两期顺序开发（Phase 1 `CatExperience` 基础经验与死亡扣经验 → Phase 2 `CatSkillTree` 三分支 18 技能树）。
4. **胜利广场 · 大猫凝视碑 / 农业订单 / 显卡挖矿 / 搜打撤地下城**（[big-cat-monument.md](ideas/big-cat-monument.md)、[backlog-ideas.md](ideas/backlog-ideas.md)、[dungeon.md](ideas/dungeon.md)）：按服主节奏逐项立项。
