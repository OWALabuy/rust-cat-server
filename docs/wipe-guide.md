# 本服清档指南

清档的核心流程是：保存、停服、备份、移走旧地图、开服检查。地图、蓝图和猫币是三件独立的事，先确定本次分别清哪些。

适用本机 `rust-public.service` 和 `server/public/`。2026-10-15 核对：启动种子为 `1799863567`、地图大小为 4250；Economics 初始余额为 0，自动随地图清币关闭。后续操作前重新核对配置；本指南不代表已执行清档。

## 先确定清档范围

| 项目 | 操作与结果 |
| --- | --- |
| 地图 | 移走 `server/public/proceduralmap.*`，新档重建地图，旧建筑、箱内物资及随存档保存的人物物资清除 |
| 蓝图 | 另外移走 `player.blueprints.*.db*`，清除已学蓝图；不移走则保留 |
| 猫币 | 单独执行 `ecowipe`；当前配置下仅清地图会保留余额 |
| 插件数据 | 保留 `carbon/data/`，由各插件自己的换档规则处理；不要整目录删除 |

清币是成长经济重置，会清除玩家积累，需提前公告。待领奖励、背包等插件记录不属于余额清除范围，不能把清币理解成清掉全部跨档权益。

## 清档操作

下列 `bash` 代码块在服务器终端执行，使用同一个终端以保留备份路径变量。标为 RCON 的命令在服务端控制台或 RCON 执行。

### 1 公告并保存

公告停服时间和地图、蓝图、猫币的处理范围，停止新活动，结算进行中活动及待核交易。确认无人交易后，在 RCON 执行：

```text
server.save
```

确认保存成功。只需要清猫币而不清地图时，直接看下方猫币命令，不必执行地图清档流程。

### 2 停服

```bash
cd /home/owalabuy/awa/rustserver
sudo systemctl stop rust-public-daily-restart.timer
sudo systemctl stop rust-public.service
systemctl is-active rust-public.service rust-public-daily-restart.timer
pgrep -a -x RustDedicated
```

两项均应为 `inactive`，最后一条应无进程输出。`is-active` 在服务停止时返回非零是正常的。若服务还在运行或有残留进程，先解决，不继续移动文件。

### 3 备份并校验

```bash
wipe_backup="$(pwd)/backups/wipe-$(date +%Y%m%d-%H%M%S)"
mkdir -p "$wipe_backup"
cp -a server/public "$wipe_backup/public"
cp -a carbon/data "$wipe_backup/data"
cp -a carbon/configs "$wipe_backup/configs"
diff -qr server/public "$wipe_backup/public"
diff -qr carbon/data "$wipe_backup/data"
diff -qr carbon/configs "$wipe_backup/configs"
```

全部复制成功，且三个比较均无差异后继续。空间不足或复制失败时先处理。备份含玩家数据和真实配置，留在忽略目录，不提交 Git；同盘备份不能防磁盘故障。

### 4 移走地图并选择是否清蓝图

移走旧地图及其轮换存档、缓存，保留可恢复原件：

```bash
mkdir -p "$wipe_backup/archived-world"
mv server/public/proceduralmap.* "$wipe_backup/archived-world/"
```

**只有本次也清蓝图时**，再执行下面两行。通配符包含数据库及可能存在的 WAL/SHM 配套文件，不能只处理主数据库：

```bash
mkdir -p "$wipe_backup/archived-blueprints"
mv server/public/player.blueprints.*.db* "$wipe_backup/archived-blueprints/"
```

若报没有匹配文件，先核对路径和实际文件名，不扩大删除范围。不要移动整个 `server/public/`，其中还有服务配置与其他持久化数据。

同种子也可以清档，会重建同一地形。需要换地形时，在启动前同步修改 `start-public.sh` 和 `start-public-wireguard.sh` 的 `+server.seed`；地图大小按本服已定的 4250 保留。仅删除 `.map`、保留旧 `.sav` 不算地图清档。

若本次配合官方版本更新，需在停服窗口另行完成 Rust/Carbon 更新与兼容检查；普通清档不要求每次重装框架。每日重启任务不会代替更新或清档。

### 5 开服检查

```bash
sudo systemctl start rust-public.service
systemctl status rust-public.service --no-pager
journalctl -u rust-public.service -n 100 --no-pager
```

等待启动完成，在 RCON 执行 `serverinfo`、`c.plugins`、`wipetitles.status`。确认新地图、Carbon 和插件正常，称号 `ready=True`。本次清币时，在维护窗口内、玩家开始交易或领奖前按下一节执行并核验余额；随后恢复定时器：

```bash
sudo systemctl start rust-public-daily-restart.timer
systemctl list-timers rust-public-daily-restart.timer --all
```

用普通玩家进服检查地图/蓝图、猫币、背包、礼包、飞机与每日奖励；公网能查询到服务器不等于客户端与玩法验收通过。

## 清除猫币命令

服务端控制台或 RCON，清除全服 Economics 余额：

```text
ecowipe
server.save
```

`ecowipe` **立即清空账户记录，无二次确认**，并自行保存 Economics 数据。没有记录的账户按初始余额读取，本服当前为 0，因此效果是全服余额归零。执行前备份 `carbon/data/Economics.json`；若刚按上述流程清档，停服备份已包含该文件。单独清币时，也先在维护窗口保存并停服备份，再开服执行。

只清某个玩家，在 RCON 使用实际 SteamID 替换占位符：

```text
SetBalance <SteamID> 0
server.save
balance <SteamID>
```

不要在终端 shell 中执行这些游戏命令。`SetBalance * 0` 只遍历已存账户；全服经济重置使用 `ecowipe` 更明确。游戏聊天命令为 `/ecowipe`，需要 `economics.wipe` 权限；本服运维优先使用服务端/RCON，不为此给普通玩家授权。

如以后确定每档都清币，可在停服时将 `carbon/configs/Economics.json` 中 `Wipe balances on new save file` 设为 `true`，初始余额保持 0，再启动。该设置会在以后创建新地图时自动清币，包括换种子；本指南不修改当前的 `false` 配置。

## 必须保留的插件记录

- `DailyRewards`：保留累计登录、未用抽奖机会和待领奖励；清币后仍可能通过领奖获得猫币。
- `WipeTitles`：保留主文件及 `.bak`；新地图自动归档旧档冠军、清本档统计，保留历届荣誉和语言偏好。
- `ServerMenu`：保留界面偏好及转账记录，不删数据解锁待核交易。
- `Backpacks`、`Kits`、`GUIShop`、`PortableMini`：保留数据和配置，按实际配置/实现核对换档后的背包、领取次数、商店计数和首召赠油。
- 其他插件的权限、配方、模板、交易回执和成长记录保持，未确认的继承规则不能通过批量删 JSON 决定。

启动失败时先停止服务和定时器并保留失败现场。需要回滚则在停服状态恢复同一备份的地图、蓝图和插件数据，换种子时也恢复对应启动参数；不要将旧地图和新档交易数据混用。

历史操作可参考 [十月清档记录](wipe-preparation-2026-10-01.md) 与 [换种子记录](map-reseed-2026-10-02.md)。

## 换图后点位核对

保留插件数据开服后，检查 `oilrig.status` 两个入口的 bound/mapMatches 与当前原生设施状态、`dome.inspect` 的 layout/Map binding、`armoredtrain.status` 的当前地表轨道，以及 `convoyevent.status` 的当前道路。未绑定时查看缺失/歧义/模板错误，不手填旧地图世界坐标。正式验证须覆盖新的纪念碑位置和朝向，不以成功加载代替点位验收。

同种子新档也必须隔离旧场次、实体和订单：车队、移动战斗、坦克奖励和突袭扩展在查询实体/位置及退款前检查档身份，旧记录留在运行数据旁的 map-review 文件供核对；不把旧退款注入新档经济。陨石固定点仅在 seed/size/WipeId 全部匹配时使用，否则走当前地图安全选点。吃枣药丸已删除卡房范围机制，保留按实体投放。
