# 服务器基础配置、插件与运维基线

## 1. 启动脚本与地图参数

本服通过两份受控启动脚本运行（均读取未入库的 `public.env` 与 `carbon/tools/environment.sh`，日志输出至 `logs/public-server.log`，端口 `28015` 游戏 / `28016` 查询 / `28017` WebRCON）：

- [start-public.sh](../../start-public.sh)：绑定本地 `127.0.0.1`。
- [start-public-wireguard.sh](../../start-public-wireguard.sh)：绑定 WireGuard 地址（`server.ip 10.77.0.2`、`rcon.ip 10.78.0.2`），设置 `+server.autouploadmap false`。
- **地图基线**：`Procedural Map`，尺寸固定 **`+server.worldsize 4250`**（保证生成完整地表铁路），当前种子 `865353429`（更换种子时**两份脚本须同步修改**并用 `bash -n` 校验）。
- `server.cfg` 关键项：`server.pve false`（由 TruePVE 托管）、`events.set_event_enabled patrol_heli false`、`patrolhelicopterai.use_danger_zones false`、`patrolhelicopterai.monument_crash false`、`hackablelockedcrate.requiredhackseconds 300`、`fps.limit 30`（对齐官方 30 FPS 基准，在远高于 `server.tickrate 10` 的前提下避免笔记本满载撞温度墙热节流）、`xmasdungeon.xmaspopulation 0`（关闭圣诞姜饼屋传送门地下城以消除频繁重建 Navmesh 引起的卡顿）、**3 折建筑维护**（`decay.bracket_0_costfraction 0.03`、`decay.bracket_1_costfraction 0.045`、`decay.bracket_2_costfraction 0.06`、`decay.bracket_3_costfraction 0.1`、`decay.high_wall_upkeep 0.06`；`decay.scale` 保持 `1`，让退坑空房在断供后仍能自然腐烂释放实体），以及**工业管线提速**（`server.conveyormovefrequency 1.5`、`server.maxitemstacksmovedpertickindustrial 24`、`server.industrialframebudgetms 1.0`、`server.industrialcrafterfrequency 2`，配合 `CatIndustrialBoost` 提高单次搬运量）。
- **Carbon 自更新禁用**：`carbon/config.json` 中 `SelfUpdating.Enabled` 与 `HookUpdates` 保持 `false`，仅在同步更新 Rust 服务端时按 [repository.md](repository.md) 手动整体升级 Carbon，防止每日重启时 Carbon 抢先升级导致与当前 Rust 服务端版本错配。

---

## 2. 每日自动重启

- 时区 `Asia/Shanghai`（UTC+8），模板位于 `config-templates/systemd/`。
- `rust-public-daily-restart.timer` 每日 **04:55** 触发（`Persistent=false`），由 `tools/daily-restart.py` 执行：
  1. `04:55`、`04:59`、`04:59:50` 全服播报。服务模板的 `--include-ru` 启用中英俄三语；未更新的服务仍按原中英双语运行。
  2. `04:59:53` 执行 RCON `server.save`（保存失败则中止重启并记日志）。
  3. `05:00` 执行 `systemctl restart rust-public.service`（停服超时 `120s`）。

---

## 3. 核心第三方插件与权限基线

| 插件 | 作用与关键配置 | 本地改动/备注 |
| --- | --- | --- |
| `TruePVE`（2.4.4） | PVE 战斗与建筑保护总规则（禁 PVP/抄家/杀睡人；原生队伍共享；禁非队友偷种植箱） | 补丁允许玩家拆多余铁路车厢、允许火烧 NPC 尸体掉包 |
| `PreventLooting`（1.16.1） | 保护箱子、熔炉、尸体、睡人、掉落包与领地柜授权 | 仅拥有者/原生队友/管理员 |
| `RestoreUponDeath`（0.6.5） + `Backpacks`（3.17.9） | 正常死亡 100% 保留主背包/快捷栏/装备/原生背包及虚拟背包 | `src/third-party/backpacks/` |
| `NTeleportation`（1.9.6） | 开放 `/home`（默认 2 家、`300s` 冷却、`5s` 读条）、全服 `/tpr` + `/tpa` + `/tpc`、`/outpost`、`/bandit`（默认 `180s` 冷却、`5s` 读条、自动生成安全区坐标、不限次、免费）与 `/tpb`（`5s` 读条），安全区允许传出；联动 `/vip` 传送特权 `vip1`/`vip2` 全线提速；标点传送 `tpmarker` 未对玩家开放 | 含 Rust 兼容性补丁 |
| `RemoverTool`（4.3.48） | 仅放行 `removertool.normal`（限本人/队友实体、单次 60s/25 个、冷却 60s、非空箱禁拆） | 含 Rust 兼容性补丁 |
| `ExtendedRecycler`（1.2.8） | 个人分解机改为 `/shop` 买（800 猫币），`/recycler.craft` 关闭；本人或队友可锤子收回 | `src/third-party/extended-recycler/` |
| `Economics`（3.9.2） + `GUIShop`（2.4.51） | 猫币账户与商店价格主库 | 含防错退款、精确身份校验与 `ServerItemIcons` 定制图标展示 |
| `BetterLoot`（4.4.0） + `RaidableBases`（3.2.x） | 战利品与 NPC 突袭基地底座 | `src/third-party/raidable-bases/`（含 Kitty 桥接） |
| `BetterChat`（5.2.15） | 单聊天标签 `[玩家]` / `[管理员]`，接入 `WipeTitles` 榜首称号 | — |
| `QuickSort` + `SortButton` + `Kits` | 存取/箱内排序、首生自动入门包 + 铁工具新手/建家包（旧 `ServerInfo` 已由自研 `CatBulletin` 替代，接管 `/info`、`/news`、`/guide` 与欢迎语） | — |
| `ZoneManager` + `AdminLogger` + `CopyPaste` + `ImageLibrary` + `InfiniteVendingStock` | 区域/日志/粘贴/图标/NPC 无限补货基础组件 | `CopyPaste`、`ImageLibrary` 与 `InfiniteVendingStock` 含本地适配 |

### `default` 组基础权限基线
`removertool.normal`、`extendedrecycler.use`、`nteleportation.home`、`nteleportation.tpr`、`nteleportation.tpoutpost`、`nteleportation.tpbandit`、`nteleportation.tpb`、`restoreupondeath.default`、`guishop.use`、`tcbatchupgrade.use`、`maininventorysort.use`、`sortbutton.use`、`kittyraidextensions.use`、`servermenu.transfer`、`catbuildsites.use`、`catraidme.use`（以及 `QuickSort`/`Backpacks`/`Kits` 基础权限；`removertool.admin/all/structure/override`、`nteleportation.tpmarker` 等高危权限保持零授权）。

### 已知待跟进运行事项
- 堆叠使用 Carbon 内置 `StackManager`（不另装堆叠插件；详见 [config-templates/stack-manager/README.md](../../config-templates/stack-manager/README.md)：废料 `20000` / 基础资源与高金、高金矿 `10000` / 油料 `5000` / 枪弹 `1024` / 火箭 `100` / C4 与手雷及枪配件 `50` / `Construction`、`Electrical`、`Traps`、`Items`、`Fun` 均 `20x`、`Component` 与 `Ammunition` `10x`；枪械/护甲/有耐久工具与电池/磁带等带状态物品锁 `1`）。
- 若 Rust 更新后原版未升级熔炉卡顿，核对 `CarbonOvenQueueCompatibility` 或 Carbon 新版修复状态。
