# 自研插件性能审计与修复

2026-10-21 按服主要求启动。解决活动卡顿及日常操作随实体、历史记录规模增长的问题，属于可靠性和性能治理；保持已确认的成本、奖池、权限和 PVE 边界。仅改仓库源码，不自动部署。

## 范围与验收

- 覆盖 `src/plugins/` 中全部 36 份源码，ZaoPills 按 `src/zao-pills/` 分块审查；第三方完整插件不纳入本轮自研审计。
- 运行文件对比仅表示文件存在与字节关系，不证明加载、启用或玩家权限。MobileEventCombat 运行文件为 0.1.5，仓库为 0.1.6，保留差异，不导入覆盖。
- 每插件核对全局钩子、定时任务、扫描/分配、持久化、批量工作、生命周期和调用的其他插件。记录实际触发条件及规模，再选择修复。
- 验证分别记录行为、操作量、真实临时文件持久化和本机 API 编译；线上耗时、普通玩家实战与部署单列，不用离线测试代替。
- 历史源码仅做风险归档，不默认重新启用；线上遗留问题保留待修状态。

## 插件台账

| 插件 | 运行文件对比（修复前） | 审计/修复进展 |
| --- | --- | --- |
| ArmoredTrainEvent | 一致 | 待逐项审查 |
| ConvoyEvent | 一致 | 待逐项审查 |
| DailyRewards | 一致 | 待逐项审查 |
| DomeEvent | 一致 | 待逐项审查 |
| GuessNumber | 一致 | 待逐项审查 |
| HeliChallenge | 一致 | 待逐项审查 |
| KittyRaidExtensions | 一致 | 待逐项审查 |
| LocalLab | 无运行文件 | 历史/替代源码，待归档检查 |
| MainInventorySort | 一致 | 待逐项审查 |
| MeteorShower | 一致 | 待逐项审查 |
| MeteorShowerAdminView | 一致 | 待逐项审查 |
| MeteorShowerPrototype | 无运行文件 | 历史/替代源码，待归档检查 |
| MeteorShowerTestView | 无运行文件 | 历史/替代源码，待归档检查 |
| MobileEventCombat | 存在差异 | 待逐项审查 |
| MobileEventRewards | 一致 | 待逐项审查 |
| MonumentEventSurvey | 一致 | 待逐项审查 |
| NightGather | 一致 | 待逐项审查 |
| NightVote | 一致 | 待逐项审查 |
| OilRigCards | 一致 | 待逐项审查 |
| OilRigDiagnostics | 一致 | 待逐项审查 |
| OilRigLootHookBridge | 无运行文件 | 历史/替代源码，待归档检查 |
| OilRigSpawnRestore | 一致 | 待逐项审查 |
| OilRigWaves | 一致 | 待逐项审查 |
| PlantAura | 无运行文件 | 历史/替代源码，待归档检查 |
| PlantLink | 一致 | 待逐项审查 |
| PlantationSurvey | 无运行文件 | 历史/替代源码，待归档检查 |
| PortableMini | 一致 | 待逐项审查 |
| PublicUtilities | 一致 | 待逐项审查 |
| ServerItemIcons | 一致 | 待逐项审查 |
| ServerMenu | 一致 | 待逐项审查 |
| ShopRecycling | 一致 | 待逐项审查 |
| TankChallenge | 一致 | 待逐项审查 |
| TankChallengeLoot | 一致 | 待逐项审查 |
| TcBatchUpgrade | 一致 | 待逐项审查 |
| WipeTitles | 一致 | 待逐项审查 |
| ZaoPills | 一致 | 待逐项审查 |

## 优先问题

1. TankChallenge/TankChallengeLoot：死亡阶段逐实体全表同步写盘；全局物品移动查找扫描归属表；分片测量遗漏登记和收尾。
2. ZaoPills：采集清理遍历全服实体/结算表、无变化强制保存；催化剂重试和容器查找扫描历史回执；周期快照仍有历史规模成本。
3. OilRigCards：每箱多个状态转换反复写完整历史账本。
4. ArmoredTrainEvent/DomeEvent/MobileEventCombat：全局物品移动存在活动实体/记录线性扫描，须检查可复用的 ConvoyEvent 容器索引方案。

## 验证与交付记录

待随每批修复更新。尚未部署或完成游戏内验收。
