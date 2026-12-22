# 清档操作手册（双周清图 · 保留蓝图）

## 1. 三类数据范围与保留原则

| 范围 | 目标文件 / 命令 | 默认策略 |
| --- | --- | --- |
| **地图清档** | 移走 `server/public/proceduralmap.*`（不可只删 `.map` 留 `.sav`） | 双周执行 |
| **蓝图保留** | `server/public/player.blueprints.*.db*`（连同 `-wal`/`-shm`） | **默认保留**（不随双周清图删除；仅在官服强制改制或特别公告清蓝图时移走） |
| **猫币清档** | 离线原子清空 `carbon/data/Economics.json` 的 `Balances` 为 `{}`，或在线 RCON `ecowipe` + `server.save` | 按本档决策执行（部分继承功能上线前 `Wipe balances on new save file` 保持 `false`） |
| **禁止整目录删除** | `carbon/data/` | **严禁整删** |

### 清档时必须保留的插件数据
- `DailyRewards`（累计登录天数、8 日进度、未使用抽奖券、待领奖励与跨档活动记录）
- `CatExperience` 与 `CatSkillTree`（`CatExperience` 跨档永久保留等级、经验与总技能点，新档仅重置自然箱去重集；`CatSkillTree` 新档自动免费退还全部已分配技能点）
- `CatPrivileges`（跨档永久保留永久特权、爵位与个人开关；新档自动清除过期的单档租用特权与上档灯具 NetID，并同步回收/重授外部插件权限）
- `WipeTitles`（含 `.bak`，新档自动归档上档冠军并重置新榜）
- `ServerMenu`（隐藏按钮/时钟偏好与转账记录）
- `PortableMini`（自动清空收起飞机并重置首召 500 油，保留收起时长设置）
- `VictoryPlaza`（换档自动识别新地图身份，清空上档坐标/待领队列并在新地图中心附近重新落成广场与海报；保留 `carbon/data/VictoryPlaza/bigcat.png` 与 `carbon/data/copypaste/victory_plaza.json`）
- `Backpacks`、`Kits`、`GUIShop`、`ShopRecycling`、权限配置与突袭基地模板

### 跨档隔离说明
`DomeEvent`、`OilRigWaves`、`ArmoredTrainEvent`、`ConvoyEvent`、`MeteorShower` 均在当前地图动态发现纪念碑、道路与铁路，不绑定旧世界坐标。`EventCore`、`M249Forge`、`FurnaceProgression`、`KittyRaidExtensions`、`ShopRecycling` 等按 `WipeId / Seed / Size` 自动隔离旧档，防止旧数据或 NetID 复用误伤。

---

## 2. 标准清档步骤

1. **通知与存盘**：提前全服公告，等待活动收尾，通过 RCON 执行 `server.save`。
2. **停服与停定时器**：
   ```bash
   sudo systemctl stop rust-public-daily-restart.timer
   sudo systemctl stop rust-public.service
   pgrep -a -x RustDedicated   # 确认无残留进程
   ```
3. **离线完整备份**：将 `server/public/`、`carbon/data/`、`carbon/configs/` 与启动脚本备份到 `backups/wipe-<时间戳>/` 并校验完整性。
4. **移除旧档与换种**：
   - 将 `server/public/proceduralmap.*` 移至备份目录；**保留** `server/public/player.blueprints.*.db*`（除非本档明确公告清蓝图）。
   - 如需换地图种子，**同时更新** `start-public.sh` 与 `start-public-wireguard.sh` 中的 `+server.seed`（保持 `worldsize 4250`），运行 `bash -n` 校验语法。
   - 若本档清空猫币，按上表原子重置 `Economics.json`。
5. **开服与体检**：
   ```bash
   sudo systemctl start rust-public.service
   ```
   等待日志出现 `Server startup complete` 与 `SteamServer Connected` 后，通过 RCON 逐项核查：
   - `serverinfo`、`c.plugins`（确认 0 failed）
   - `eventcore.status`、`wipetitles.status`、`oilrig.status`、`dome.inspect`
   - `armoredtrain.status`、`convoyevent.status`、`recycling.status`、`zao.status`、`furnaceprogression.status`、`catexp.status`、`catskill.status`、`catvip.status`、`vp.status`、`catorders.status`
   - 若 `FurnaceProgression` 报 `World changed` 安全停机提示，重载一次使其绑定新档。
6. **恢复每日重启定时器**：
   ```bash
   sudo systemctl start rust-public-daily-restart.timer
   systemctl list-timers rust-public-daily-restart.timer
   ```
