# CatBuildSites 自定义可回收建造场地

`CatBuildSites` 是自研开源（Carbon / Oxide 通用、零 Harmony）的动态建造场地插件，无需 RustEdit 即可在任意程序化地图的空中、海面与陆地生成持久化且可干净回收的建造场地，并支持玩家使用原生建造图纸（Building Plan）直接自由放置地基与建筑块。

## 源码与配置

- 插件源码：[CatBuildSites.cs](file:///home/owalabuy/awa/rustserver/src/plugins/CatBuildSites.cs)
- 配置模板：[CatBuildSites.json](file:///home/owalabuy/awa/rustserver/config-templates/cat-build-sites/CatBuildSites.json)
- 预设目录：`carbon/data/CatBuildSites/presets/*.json`（首次加载自动生成 4 套默认预设，支持服主自由增删改与跨服共享）
- 存档数据：`carbon/data/CatBuildSites/sites.json`（按 `WipeId` / `World.Seed` / `World.Size` 自动换档隔离）

## 默认 4 套零杂物预设

所有默认预设均采用已修复完好态 `airwolf_helipad.repairable`（`ForceRepairedState(true)`）与全封闭 `admin_rock_formation_a` / 锁死物理满气 `HotAirBalloon` 拼接，无树、无杂物、无防建冲突，建基甲板 100% 净空。

| 预设 ID | 名称 | 类型 | 建基面积 | 结构构成 |
| --- | --- | --- | --- | --- |
| `sky_rock_island` | 巨型浮空岩台空岛 | `sky` | `35×40m`（约 `11×13` 地基） | 2×2 完好停机坪甲板 + 5 块倒扣大岩石严密封底 |
| `sky_airship` | 天空航母飞艇 | `sky` | `35×20m`（约 `11×6` 地基） | 2×1 完好停机坪主甲板 + 3 颗锁死满气大热气球（预留 13.5m 净空） |
| `ground_rock_bunker` | 巨岩掩体地堡 | `ground` | `35×20m`（约 `11×6` 地基） | 2×1 完好停机坪平底 + 三面与高拱顶大岩石自然山洞包裹（正面敞开，无科学家） |
| `sea_island` | 海上超级浮岛 | `sea` | `35×40m`（约 `11×13` 地基） | 2×2 完好停机坪抬高防浪甲板 + 4 块倒扣岩石礁座 |

## 核心特性

- **原生图纸自由建基**：所有建基面均位于 Unity `Layer 16 (World)`，玩家直接掏出 Building Plan 即可出蓝影自由放置方形/三角地基，稳固度 100%，无需预铺固定地基。
- **落地前预览与后悔回收**：扔出场地信标或输入 `/site preview <预设名>` 可先预览位置、朝向与高度（支持 `/site rot`、`/site height`、`/site move` 微调）；确认前不消耗信标。落地后若场地内尚未修建玩家建筑/部署物，物主可通过 `/site reclaim` 完整收回场地并退还信标。
- **重启持久化与彻底回收**：场地实体随存档保存并在重启后自动重新稳固（保持停机坪完好、热气球锁死不漂移、外壳无敌防腐烂）；管理员 `/killsite` 或 `/killallsites` 可彻底清除实体零残留。
- **清档自动刷默认关闭**：`AutoSpawnOnWipe` 默认 `false`，服主可按需在配置中开启并分别控制 `ground` / `sea` / `sky` 数量。
- **内置蓝图导出器**：管理员在游戏内拼好结构后，执行 `/site export <新预设名> [半径] [sky|sea|ground]` 即可一键导出 JSON 预设并与其他服务器共享。

## 权限与命令

- `catbuildsites.use`：普通玩家使用信标与 `/site` 预览/确认/回收命令
- `catbuildsites.admin`：管理员生成、发放信标、删除、导出与重载命令

### 玩家命令

- `/site list` — 查看所有可用场地预设
- `/site preview <预设名>` — 预览落点与朝向（或直接扔出场地信标触发）
- `/site rot <角度>` / `/site height <±米>` / `/site move` — 微调预览朝向、高度、落点
- `/site confirm` / `/site cancel` — 确认生成 / 取消预览
- `/site reclaim` — 回收尚未建造的个人空场地并退还信标
- `/site up` — 可选快捷登岛（默认 `AllowSkyAccessCommand: false`，按需开启）

### 管理员与 RCON 命令

- `/spawnsite <预设名> [高度]` — 在当前位置立即生成场地
- `/killsite [siteId]` — 清理准星对准（或附近/指定 ID）的整座场地
- `/killallsites` — 清空全服自定义场地
- `/givesite <预设名> [玩家名/SteamID] [数量]` — 发放自定义皮肤场地信标
- `/respawnsites` — 按 `AutoSpawnCounts` 手动触发一次自动刷点
- `/site export <预设名> [半径] [类型]` — 导出周边场地零件为 JSON 预设
- `/site reload` — 重载预设目录
- RCON：`catbuildsites.give`、`catbuildsites.spawn`、`catbuildsites.killall`、`catbuildsites.list`
