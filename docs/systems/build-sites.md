# CatBuildSites 自定义可回收建造场地

`CatBuildSites` 是自研开源（Carbon / Oxide 通用、零 Harmony）的动态建造场地插件，无需 RustEdit 即可在任意程序化地图的空中、海面与陆地生成持久化且可干净回收的建造场地，并支持玩家使用原生建造图纸（Building Plan）直接自由放置地基与建筑块。

## 源码与配置

- 插件源码：[CatBuildSites.cs](file:///home/owalabuy/awa/rustserver/src/plugins/CatBuildSites.cs)
- 配置模板：[CatBuildSites.json](../../config-templates/cat-build-sites/CatBuildSites.json)
- 3D Web 可视化编辑器：[tools/site-editor/README.md](../../tools/site-editor/README.md)（纯静态 Three.js 网页，双击 `index.html` 即可拼装空岛并导出跨服通用预设 JSON）
- 预设目录：`carbon/data/CatBuildSites/presets/*.json`（首次加载自动补齐 9 套默认预设，不覆盖服主自定义修改，支持跨服共享）
- 存档数据：`carbon/data/CatBuildSites/sites.json`（按 `WipeId` / `World.Seed` / `World.Size` 自动换档隔离，具备存档三态硬写锁防覆盖保护）

## 默认 9 套零遮挡预设

9 套预设分为两条视觉路线：
- **纯自然岩石平台（空岛 / 海岛，4 套）**：`sky_rock_mini`、`sky_rock_island`、`sea_mini_atoll`、`sea_island` 去除铁质停机坪，直接采用倒扣封闭大岩体 `admin_rock_formation_a`（`Layer 16 World`）构成自然岩石平顶与悬崖岛底，风车与航标灯贴合岩缘布置；
- **纯平钢铁停机坪甲板（5 套）**：`sky_airship`、`sky_turbine_citadel`、`sea_turbine_rig`（钻井台保留停机坪）、`ground_rock_bunker`、`ground_mesa_fortress` 采用已修复完好态 `airwolf_helipad.repairable`（`ForceRepairedState(true)`）作为工业甲板，风车/灯光不可被玩家拾取或乱接线。

| 预设 ID | 名称 | 类型 | 建基规格 | 商店单档价 | 结构与装饰 |
| --- | --- | --- | --- | --- | --- |
| `sea_mini_atoll` | 独狼海上礁台 | `sea` | 自然礁顶（`~22×20m`，约 `5×6` 地基） | `15,000` | 2 块倒扣自然岩礁平顶（无停机坪）+ 岸缘暖色航标灯 |
| `sky_rock_mini` | 独狼精致浮空岛 | `sky` | 自然岩顶（`~22×20m`，约 `5×6` 地基） | `20,000` | 2 块倒扣封闭浮石平顶（无停机坪）+ 底部双斜挂风车推进器 + 岩缘橘色航标灯 |
| `ground_rock_bunker` | 巨岩掩体地堡 | `ground` | `2×1`（`~31×18m`，约 `10×6` 地基） | `30,000` | 2×1 纯平洞底 + 6 块咬合巨岩围成三面山体与高拱顶自然山洞 + 洞顶双航标灯（正面敞开，零科学家） |
| `sea_turbine_rig` | 海上风电钻井台 | `sea` | `2×1`（`~31×18m`，约 `10×6` 地基） | `38,000` | 2×1 抬高防浪铁甲板 + 侧礁外挂 2 台海风发电机 + 外角完整灯塔信标 + 水下探照灯 |
| `sky_airship` | 天空航母飞艇 | `sky` | `2×1`（`~31×18m`，约 `10×6` 地基） | `45,000` | 2×1 完好停机坪主甲板 + 上方 3 颗锁死满气热气球（预留 13.5m 净空）+ 船底双垂直风车与双侧推风车 + 探照灯与航标灯 |
| `ground_mesa_fortress` | 拔地高台平层 | `ground` | `2×2`（`~31×35m`，约 `10×11` 地基） | `55,000` | 抬高 7.5m 的 2×2 纯平大平层广场 + 8 块双层自然巨岩悬崖托底（崎岖山地原地起大平层） |
| `sea_island` | 海上超级浮岛 | `sea` | 自然岩顶（`~36×38m`，约 `10×11` 地基） | `65,000` | 4 块咬合倒扣自然巨岩海岛（无停机坪）+ 四角岸缘航标灯 |
| `sky_rock_island` | 巨型浮空岩台空岛 | `sky` | 自然岩顶（`~36×38m`，约 `10×11` 地基） | `80,000` | 5 块咬合倒扣浮空巨岩平台（无停机坪）+ 岛底四角 4 台斜挂旋转风车涡轮 + 4 盏橘色航标灯 |
| `sky_turbine_citadel` | 浮空涡轮堡垒 | `sky` | `2×2`（`~31×35m`，约 `10×11` 地基） | `100,000` | 2×2 科幻风铁甲板 + 底面 4 台垂直倒挂巨型风车阵列 + 中心倒挂灯塔能量核心 + 4 盏探照灯与蓝色航标灯 |

## 核心特性

- **原生图纸自由建基**：所有建基面均位于 Unity `Layer 16 (World)`，玩家直接掏出 Building Plan 即可出蓝影自由放置方形/三角地基，稳固度 100%，无需预铺固定地基，也无需开放高风险的穿山建筑权限。
- **落地前预览与后悔回收**：扔出场地信标或输入 `/site preview <预设名>` 可先预览位置、朝向与高度（支持 `/site rot`、`/site height`、`/site move` 微调；空中场地默认与上下限均按相对地表/海面 `Max(terrainY, waterY)` 计算，默认 `65m`、范围 `40–140m`）；确认前不消耗信标。落地后若场地内尚未修建玩家建筑/部署物，物主可通过 `/site reclaim` 完整收回场地并退还信标。
- **重启持久化与彻底回收**：场地实体随存档保存并在重启后自动重新稳固（保持停机坪/灯塔完好、热气球锁死不漂移、风车持续旋转且防拆防拾取、探照灯与航标灯免电常亮）；管理员 `/killsite` 或 `/killallsites` 可彻底清除实体零残留。
- **清档自动刷默认关闭**：`AutoSpawnOnWipe` 默认 `false`，服主可按需在配置中开启并分别控制 `ground` / `sea` / `sky` 数量。
- **信标全链路多语言（ZH / EN / RU）与商店专柜**：全部 9 套预设名及信标道具名接入 `preset.<id>` 多语言表，按持有者语言在入包、堆叠、登录、切指令时自动刷新（进箱子/落地时自动显示中英双语），已通过标准 `GUIShop` `ItemProvider` 上架 `/shop`「园区地产 / Luxury Sites」专柜（单档清零、仅售不回收、每人同时限占 1 座；玩家消耗信标正式落成时默认触发空/海/陆分场景富裕部全服三语播报，单人播报冷却 `600s` 防刷屏，可通过 `BroadcastSiteSpawn` / `BroadcastCooldownSeconds` 配置）。
- **内置轻量级游戏内微调编辑器**：管理员可直接刷零件、准星选中微移/旋转/复制/删除并一键导出成标准 JSON 预设，方便多服共享。

## 权限与命令

- `catbuildsites.use`：普通玩家使用信标与 `/site` 预览/确认/回收命令（已授予 `default` 组）
- `catbuildsites.admin`：管理员生成、发放信标、删除、微调编辑、导出与重载命令

### 玩家命令

- `/site list` — 查看所有可用场地预设
- `/site preview <预设名>` — 预览落点与朝向（或直接扔出场地信标触发）
- `/site rot <角度>` / `/site height <±米>` / `/site move` — 微调预览朝向、高度、落点
- `/site confirm` / `/site cancel` — 确认生成 / 取消预览
- `/site reclaim` — 回收尚未建造的个人空场地并退还信标
- `/site up` — 可选快捷登岛（默认 `AllowSkyAccessCommand: false`，按需开启）

### 管理员、编辑器与 RCON 命令

- `/spawnsite <预设名> [高度]` — 在当前位置立即生成场地
- `/killsite [siteId]` — 清理准星对准（或附近/指定 ID）的整座场地
- `/killallsites` — 清空全服自定义场地
- `/givesite <预设名> [玩家名/SteamID] [数量]` — 发放自定义皮肤场地信标
- `/respawnsites` — 按 `AutoSpawnCounts` 手动触发一次自动刷点
- `/site add <helipad|rock|rockmed|cliff|balloon|windmill|lighthouse|searchlight|siren_orange|siren_blue|lantern>` — 刷出编辑零件并自动选中
- `/site pick` — 选中准星指向的零件
- `/site nudge <dx> <dy> <dz>` — 按世界坐标微移选中零件
- `/site spin <rx> <ry> <rz>` — 按三轴角度旋转选中零件
- `/site clone [dx] [dy] [dz]` — 复制选中零件并可选偏移
- `/site del` / `/site editclear` — 删除选中零件 / 清空本次临时编辑零件
- `/site export <预设名> [半径] [sky|sea|ground]` — 导出周边场地零件为 JSON 预设
- `/site reload` — 重载预设目录
- RCON：`catbuildsites.give`、`catbuildsites.spawn`、`catbuildsites.killall`、`catbuildsites.list`
