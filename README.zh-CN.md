![小猫咪 PVE 服务器横幅](docs/assets/server-list/header.png)

<p align="center">
  <a href="README.md">English</a> |
  <strong>简体中文</strong> |
  <a href="README.ru.md">Русский</a>
</p>

# 小猫咪 PVE（CatServer）

> **“这里的玩家都很友善”——对玩家成立，对 NPC 属于误导性宣传。**

本仓库公开维护 **小猫咪 PVE（CatServer）** Rust **Carbon** 公益服务器的全部核心策划、32 个自研插件源码、必要的第三方插件适配、脱敏配置模板与运维手册——主打“温馨田园与生命科学 / 四大部反乌托邦反差”风格，零氪金、无 VIP、对 Linux 玩家友好。

---

## 进服信息

| 项目 | 说明 |
| --- | --- |
| 服务器名 | `[EN/CN/RU] CatServer 小猫咪 PVE\|Linux\|KeepInv/Skills/NoP2W` |
| 核心规则 | 纯净 PVE、死亡不掉落、3 折建筑维护、零氪金无 VIP、中/英/俄三语界面与文案、Linux 友好（`SelectiveEAC`） |
| 清档周期 | 半月清图 · 保留蓝图 |
| 服务器规模 | 10 人温馨公益小窝 |
| 玩家交流群 | QQ 群：`957294766` |

---

## 自研插件一览（31 个）

全部自研插件源码位于 [src/plugins/](src/plugins/)，玩法数值外置在 [config-templates/](config-templates/)，并内置中 / 英 / 俄三语玩家文案。

### 世界与公共活动
- [EventCore.cs](src/plugins/EventCore.cs) — 世界活动共用的归属保护、地图标记、防抢箱与生命周期工具。
- [OilRigWaves.cs](src/plugins/OilRigWaves.cs) — 卡片解锁的四档大小油井波次挑战。
- [ConvoyEvent.cs](src/plugins/ConvoyEvent.cs) & [ArmoredTrainEvent.cs](src/plugins/ArmoredTrainEvent.cs) — 四档公路装甲车队与地表装甲列车遭遇战。
- [DomeEvent.cs](src/plugins/DomeEvent.cs) — 多波次大铁球攻防活动与定制奖励箱。
- [MeteorShower.cs](src/plugins/MeteorShower.cs) — 陨石巨矿坠落、定时宝箱与 C4 耐久返还凭证。
- [KittyRaidExtensions.cs](src/plugins/KittyRaidExtensions.cs) — 基于 `RaidableBases` 的五档（简单 / 普通 / 困难 / 专家 / 噩梦）付费私人突袭基地与野外自动补位公共基地（`GPL-3.0-or-later`）。

### 玩家召唤挑战
- [HeliChallenge.cs](src/plugins/HeliChallenge.cs) & [TankChallenge.cs](src/plugins/TankChallenge.cs) — 四档召唤武装直升机与布拉德利坦克首领战，带个人归属战利品保护。

### 制药、成长与生产体系
- [ZaoPills.cs](src/plugins/ZaoPills.cs) — 自研炼丹与活体器官采集系统（“吃枣药丸 / 化学极乐”）：个人白天视野、水下自由呼吸、生命上限蓝丸、自动修耐久 502 胶水、瞬回华子、无冷却重生药等。
- [CatExperience.cs](src/plugins/CatExperience.cs) — 跨档保留的 60 级账户经验体系，支持每日限额 1:1 猫币兑换经验。
- [CatSkillTree.cs](src/plugins/CatSkillTree.cs) — 富裕部 / 和平部 / 真理部三分支 18 节点技能树，每次清档自动免费全洗。
- [M249Forge.cs](src/plugins/M249Forge.cs) — 十档 M249 轻机枪锻造强化线。
- [FurnaceProgression.cs](src/plugins/FurnaceProgression.cs) — 27 档熔炉冶炼升级树。
- [PlantLink.cs](src/plugins/PlantLink.cs) — 零 Harmony 同层一键种田、同品种收获清枯与同基因克隆（`/plink`）。

### 经济、特权与园区生活
- [CatPrivileges.cs](src/plugins/CatPrivileges.cs) — 零氪金猫币特权执照局（`/vip`），支持单档租用与跨档永久买断（同档可补差价）：火箭筒 2–5 连发、`/rec`、`/rep`、秒搓、载具免油、2/3 页大背包、传送升级、全屋工作台、非植物家装免电照明与尊贵爵位。
- [CatOrders.cs](src/plugins/CatOrders.cs) — 富裕部三档农牧组合订单、每日进度里程碑抽奖，以及每日 1 猫币食堂打烊剩菜盲盒（`/order`）。
- [VictoryPlaza.cs](src/plugins/VictoryPlaza.cs) — 跨档自动落成的粗野主义大猫凝视碑、零依赖大猫巨幅海报与碑前专属弗兰肯斯坦献花台（单花 / 三花献礼得经验、奖池与全服礼炮）。
- [RoamingBoss.cs](src/plugins/RoamingBoss.cs) — 野外常驻山地纯近战首领「坤」（公鸡服 + 鸡窝帽 + 砍刀、10,000 血至死零回血、5 大技能与半血唤随从、击杀掉受保护尸体包必出巨型蓝色药丸）。
- [CatFacilityFlavor.cs](src/plugins/CatFacilityFlavor.cs) — 《1984》四大部园区广播、反讽 NPC 死因播报与极客终端语录。

### 日常、界面与 QoL
- [ServerMenu.cs](src/plugins/ServerMenu.cs) — 统一的三语 `/menu` 功能大厅与玩家间猫币转账。
- [DailyRewards.cs](src/plugins/DailyRewards.cs) — 按真实在线时长结算的每日签到抽奖与限时活动中心（`/daily`）。
- [WipeTitles.cs](src/plugins/WipeTitles.cs) — 12 项清档排行榜称号、历史档案与全服本档/累计在线时长统计面板（`/stats`）。
- [PortableMini.cs](src/plugins/PortableMini.cs) — 随身召唤迷你直升机（`/mini`）。
- [TcBatchUpgrade.cs](src/plugins/TcBatchUpgrade.cs) — 领地柜一键批量升级建筑。
- [ShopRecycling.cs](src/plugins/ShopRecycling.cs)、[MainInventorySort.cs](src/plugins/MainInventorySort.cs)、[ServerItemIcons.cs](src/plugins/ServerItemIcons.cs)、[PublicUtilities.cs](src/plugins/PublicUtilities.cs)、[NightGather.cs](src/plugins/NightGather.cs)、[NightVote.cs](src/plugins/NightVote.cs)、[GuessNumber.cs](src/plugins/GuessNumber.cs) — 一键清包出售/回收、主背包整理、自定义物品图标、公共水电维护、夜晚 5 倍采集、投票跳夜与公屏猜数字小游戏。

---

## 文档导航与目录结构

- 全服玩法现状与待办总览：[docs/overview.md](docs/overview.md)
- 开发、离线编译与部署规范：[docs/ops/repository.md](docs/ops/repository.md)
- 双周清档操作清单：[docs/ops/wipe-guide.md](docs/ops/wipe-guide.md)
- 协作与工程规范：[AGENTS.md](AGENTS.md)

| 路径 | 内容说明 |
| --- | --- |
| `docs/overview.md` | 全服定位、已上线系统索引与路线图 |
| `docs/systems/` | 已上线核心系统的现行规则、数值与命令 |
| `docs/ideas/` | 未开发玩法策划与反差文案库 |
| `docs/ops/` | 服务器基线配置、清档手册与仓库运维流程 |
| `docs/assets/` | 服务器横幅、自定义物品图标与界面预览素材 |
| `src/plugins/` | 自研 Carbon 插件源码 |
| `src/third-party/` | 本地修改过的第三方插件，保留上游许可与 `NOTICE.md`（见 [src/README.md](src/README.md)） |
| `config-templates/` | 去除凭据与玩家数据的 JSON/cfg 配置示例模板 |
| `manifests/` | 服务端版本更新与文件哈希清单 |
| `tools/` | 离线真 DLL 编译、仓库边界校验、图标与配置生成脚本 |
| `start-public*.sh` | 服务器启动脚本（依赖本地未入库的 `public.env`） |

---

## 本地校验

运行目录（`carbon/`、`server/`、`backups/`、`logs/`）、凭据、玩家数据与服务端二进制均通过 `.gitignore` 排除在 Git 之外。

提交前请运行：

```sh
python3 tools/check-repo.py
git status --short
```

---

## 开源许可

- 本仓库中的**原创源码、文档、配置模板与工具**采用 **MIT 许可**，详见 [LICENSE](LICENSE)。欢迎其他 Rust 服主与 Carbon 开发者自由使用、学习与二次改造。
- **例外与第三方代码**：顶部声明了其他许可的文件（如采用 `GPL-3.0-or-later` 的 [src/plugins/KittyRaidExtensions.cs](src/plugins/KittyRaidExtensions.cs)）、附带 `.NOTICE.md` 声明的文件，以及 [src/third-party/](src/third-party/) 下的第三方改版插件，均沿用各自原有的上游许可与来源声明（详见 [src/README.md](src/README.md)）。
