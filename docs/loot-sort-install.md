# Better Loot / Quick Sort 安装记录

更新时间：2026-09-22（Asia/Shanghai）

## 版本与来源

| 插件 | 版本 | 官方页面 | 已安装源码 SHA-256 |
| --- | --- | --- | --- |
| BetterLoot | 4.4.0 | https://umod.org/plugins/better-loot | `9b87383415c1ffcdf2440ccf5b7eaccc5fc005bc28432e9b818cb7a05456dcac` |
| Quick Sort | 1.8.11 | https://umod.org/plugins/quick-sort | `3288a859c8ab0531e4cbdbd7b988c9bbe895001b25da988750ba848076c663c9` |

两个 `.cs` 文件均直接从 uMod 官方下载端点取得，未修改源码，也未使用第三方整合包。

## 当前实际状态

### BetterLoot

- 插件已编译并处于 loaded 状态。
- `carbon/configs/BetterLoot.json` 中共发现 111 个 watched entries，启用数为 0。
- `carbon/data/BetterLoot/LootTables.json` 中共生成 80 个容器表，`Is Prefab Enabled?` 启用数为 0。
- 运行日志确认：`Using '0' active of '80' supported container types`、`Populated (0) supported loot containers.`
- `Remove Stacked Containers` 为 false，避免插件安装阶段删除重叠容器。
- `Auto enable new prefabs found on wipe` 为 false，后续新容器不会在清档日自动接管。
- `betterloot.admin` 为 0 users / 0 groups。
- 当前不会接管新生成的世界掉落。后续配置者需要明确选择 watched prefabs 和对应 loot table 后再重载插件。

BetterLoot 4.4.0 没有全局 Enabled 开关，而且其首次初始化会遍历现存容器。安装时先加载了临时阻断插件并预置全部 watched entries 为 false，再生成默认表。首次初始化日志仍报告 `Populated (3) supported loot containers`，说明三个初始化路径没有被临时钩子挡住；这三个当时存在的容器可能被按 BetterLoot 从原生表导出的 1 倍设置重新填充。未对全图执行刷新命令，也未对其余世界战利品进行主动重写。因为没有逐容器内容快照，没有进行猜测性回滚。随后已将全部 80 个容器表禁用并复载确认 0 active / 0 populated，临时阻断插件也已移除。

### Quick Sort

- 插件已编译并处于 loaded 状态。
- 保留官方默认生成配置，未修改 UI、自动拾取、容器类型或延迟。
- `quicksort.use`、`quicksort.lootall`、`quicksort.autolootall` 均为 0 users / 0 groups。
- 因 `quicksort.use` 未授予任何玩家，当前玩家不会看到 Quick Sort UI，也不能使用 `/qs` 功能。

### Carbon StackManager

- `carbon/modules/StackManager/config.json` 的 `Enabled` 当前为 false。
- 本次未修改模块状态或堆叠倍率；后续可以单独配置，但不属于本次安装。

## 文件与备份

- `carbon/plugins/BetterLoot.cs`
- `carbon/plugins/QuickSort.cs`
- `carbon/configs/BetterLoot.json`
- `carbon/configs/QuickSort.json`
- `carbon/data/BetterLoot/Blacklist.json`
- `carbon/data/BetterLoot/LootGroups.json`
- `carbon/data/BetterLoot/LootTables.json`
- `carbon/data/QuickSort.json`

安装前权限数据、StackManager 状态，以及首次生成但尚未禁用的 BetterLoot 表备份在 `backups/loot-sort-install-20260922-071428/`。备份目录不参与 Carbon 自动加载。

## 验证

- Carbon `c.plugins` 显示 BetterLoot 4.4.0、Quick Sort 1.8.11 均 loaded，unloaded plugins 为 0，failed plugins 为 0。
- 官方源码哈希与下载文件一致。
- BetterLoot 与 Quick Sort 的配置和数据 JSON 均可解析。
- BetterLoot 复载后为 0 active tables、0 populated containers。
- 四个相关权限均未授予用户或组。
- 未重启服务器、未清档、未更改地图/种子、未修改 StackManager。
