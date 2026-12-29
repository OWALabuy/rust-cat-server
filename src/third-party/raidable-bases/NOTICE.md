# Raidable Bases 本服桥接与适配说明

- **上游信息**：作者 `nivex`，本地源码基线版本 `3.2.0`（局部合入 uMod 免费版 `3.2.4` 树附属物与蜂巢恢复逻辑），项目页 https://umod.org/plugins/raidable-bases 。
- **许可声明**：上游与本地修改均遵循 `GPL-3.0-or-later`；许可证正文见 `src/licenses/GPL-3.0.txt`。本文件包含本服定制桥接与服务端 API 适配，不可视为未修改的上游原件。

## 本服修改摘要

- **Kitty Bridge v6（配合 `KittyRaidExtensions`）**：
  - 提供 `KittyApiVersion`（v6）、`KittyValidate`、`KittyValidateLoot`、`KittySpawn`（私人付费基地）、`KittySpawnPublic`（公共自动补位基地）、`KittySetDeadline`、`KittyCancel`、`KittyForget`、`KittyStatus` 接口，复用上游选址、CopyPaste 队列与实体清理流程。
  - **公共与私人战区归属**：私人基地按购买时队伍快照锁定；公共基地在首次有效伤害时由扩展记录原生 Rust 队伍快照并锁定战区与战利品归属直至活动结束（不通过 Friends/Clans 或后续组队变动扩权），无主公共基地超时结束时不触发领地柜战利品掉落，清理阶段无掉落清空 `ContainerIOEntity`。
  - **定制战利品计划（`KittyLootPlan`）**：支持随机总格数预算、CopyPaste 模板容量预检与生成后复核；按箱子、领地柜、熔炉、冰箱、衣柜分类投放，保证枪械/零件/矿石与固定爆炸物保底（普通箱放不下时回退至领地柜），整座基地 `Tea` 组最多执行一次（有冰箱时总计 1–2 瓶）。
  - **地图标记与多语言**：支持自定义标记颜色、中英俄三语归属标签、国际分钟单位 `m` 及同步到期时间；公告与附近基地提示通过 `GetKittyRaidLabel` 读取实际难度档位，命令回复与方位提示按收件人语言（含俄语地区码归一）输出，俄语词条见 [RaidableBases.json](../../../config-templates/pve-essentials/lang/ru/RaidableBases.json)。
- **Rust 服务端 API 兼容适配**：
  - 炮塔、霰弹枪陷阱与防空导弹的 `onPreItemRemove` 委托签名补充 `BasePlayer` 参数。
  - 适配树附属物与防空目标接口变更：采用 `RespawnInfo` 与 `HandleHiveAt` 维护关联蜂巢与树附属物恢复，防空站点改读 `SamSite.serverTargets`。
  - 移除已废弃的 `ConVar.AI.useUnityNavmesh` 旧分支，统一走 `RustNavigation` / `RustNavAgent` 导航路径；蓝图物品定义通过 `ItemManager.FindItemDefinition("blueprintbase")` 获取。
- **存档三态保护**：`LoadPlayerData()` / `SaveData()` / `SavePlayerData()` 先校验 `ExistsDatafile(Name)`，读取异常或反序列化为空时置位 `_playerDataLoadFailed` 硬写锁，禁止用空对象覆盖磁盘原 `RaidableBases.json`。
