# 2026 年 10 月清档准备记录

记录时间：2026-10-01 23:00（北京时间）。本文件记录准备状态，不代表已经执行清档。

## 时间与本服计划

- [Facepunch 官方清档计时说明](https://wiki.facepunch.com/rust/server-wipe-timer)：每月第一个星期四 19:00 伦敦时间为月度强制地图清档窗口。本次对应 2026-10-02 02:00 北京时间（2026-10-01 18:00 UTC）。
- 运行中的服务器 `wipetimer.printwipe` 也显示 2026-10-01 19:00 `Europe/London`；`server.tags` 当前为 `biweekly,pve`。倒计时是清档日提示，不是自动更新、自动备份或自动清蓝图的任务。
- 服主已确认本次跟随官方窗口，于北京时间 2026-10-02 02:00 开始清档并清蓝图。之后半月清档的具体日历仍待制定，不能仅凭 `biweekly` 标签自动执行。

## 已检查与已完成

- 当前地图：`proceduralmap.4250.20260921.288`，启动脚本固定地图大小 4250、种子 20260921。
- 当前每日定时任务只在北京时间 04:55 提醒并于 05:00 重启；服务启动脚本没有 Steam 更新或清档步骤。因此更新发布后不能指望自动清档。
- 已通过 RCON 执行 `server.save`。已把 `server/public/`、`carbon/data/`、`carbon/configs/` 复制到本机忽略目录 `backups/prewipe-20261001-2300/`，约 331 MiB；当前 `.sav` 与 `Economics.json` 的原件和备份 SHA-256 一致。实际清档前还需再保存并补一次增量备份，以包含此后玩家活动。
- 本机检查时有约 69 GiB 可用空间。备份位于同一块磁盘，不能代替异机备份；若要防整盘故障，应另存一份。

## 必须先解决的数据继承冲突

- `carbon/configs/Economics.json` 原为 `Wipe balances on new save file: true`，插件 `OnNewSave` 会直接清空全部余额。为防误清，已把运行配置设为 `false` 并热重载 Economics；`c.plugins` 回报失败插件 0 个。清档前数据文件记录 4 个账户，合计 15059.96 猫币，原件已备份。服主决定这次先完整备份、暂不定比例，新档暂时全额沿用猫币，后续再结算。此为临时安排；如玩家在结算前消费或获得猫币，未来按清档前余额扣减的具体办法还需另定。
- 经验值跨档保留已确定，但基础经验和技能树经验系统目前尚未实现。不能承诺本次有可继承的经验余额；以后实现时应将经验存于独立账户并验证跨地图保留。
- `Kits` 配置会在清档时重置玩家领取记录；`Backpacks` 已启用清档规则；`GUIShop` 配置会在地图变化时清数据；`DailyRewards` 策划要求保留累计登录、未用抽奖机会和待领奖励；`PortableMini` 策划要求新档重置飞机记录并重新允许首次赠油。这些插件的实际清档行为还需在执行前逐项核对和执行后验收。

## 实际清档窗口的操作顺序

1. 公告停服窗口，检查在线玩家并停止新活动。最终 `server.save`。当前操作账号没有免密 sudo；服主需在窗口开始时执行 `sudo systemctl stop rust-public.service rust-public-daily-restart.timer`，确认服务停止后再做停服状态下的存档和插件数据备份及校验。
2. 核实官方服务端更新已发布，更新 RustDedicated／Carbon 并检查插件兼容性。服务端更新和清档是两步，不依赖每日重启自动完成。
3. 按已确认规则处理地图与蓝图文件、猫币迁移和各插件清档数据；保留应继承的记录。保留清档前完整备份，不直接覆盖备份原件。
4. 操作完成后由服主执行 `sudo systemctl start rust-public.service rust-public-daily-restart.timer`。确认服务器日志、加载插件、蓝图重置、猫币继承、礼包／背包／飞机／每日奖励的行为，并从公网验证连接。记录客户端实测与仍待验收项目。

官方更新未发布、最终备份未完成或服务未停止时，不执行第 3、4 步。

## 2026-10-02 02:05 起的执行记录

- 服主执行停服操作后，`rust-public.service` 与 `rust-public-daily-restart.timer` 均为 `inactive`，没有残留 RustDedicated 进程。停服时的最新地图存档时间为 02:01:45。
- 停服状态下的最终备份位于 `backups/prewipe-final-20261002-0205/`，约 1.1 GiB，包含 `server/public/`、`carbon/data/`、`carbon/configs/` 及更新前的关键服务端文件。地图存档和 Economics 数据的原件与备份 SHA-256 相同。此备份仍在同一物理磁盘。
- SteamCMD 已成功完成 App 258550 更新和校验；本地 build ID 从 `25353106` 更新到 `25653776`。Carbon 的自更新配置已开启，但只能在新服务启动时检查其实际更新及插件加载情况。
- 已将运行目录中 12 个旧 `proceduralmap.*` 文件和 1 个 `player.blueprints.17.db` 移入最终备份的 `archived-world/`，运行目录现在没有旧地图存档和蓝图数据库。配置、权限、Economics、DailyRewards 等其他持久化数据未移动。
- 下一步：服主启动服务及定时器，随后核对新地图存档、蓝图重置、Economics 余额、Carbon／插件加载和公网连接。上述项目在启动前均不能标为已验收。

## 新档启动与验收记录

- 首次启动时 Carbon 2.0.259 的自动更新下载失败，日志报告缺少 `carbon/temp/patch.zip`，并出现新 Rust 协议下的 Hook 解析错误。已从 [Carbon 官方 production 发布包](https://github.com/CarbonCommunity/Carbon/releases/tag/production_build)下载 `Carbon.Linux.Release.tar.gz`，先解压检查，停服后仅覆盖框架文件，排除插件源码、配置和玩家数据目录。再次启动时预加载日志确认 Carbon 2.0.261 已加载。
- Rust 更新改变了物品容器回调签名。Backpacks 3.17.7 和 Raidable Bases 3.2.0 在首次启动时分别编译失败；已在 `src/third-party/backpacks/` 和 `src/third-party/raidable-bases/` 做最小兼容修改并部署。启动后 `c.plugins` 显示 45 个脚本插件，Backpacks 与 Raidable Bases 均已加载，失败／卸载插件均为 0；首次失败记录仍留在启动日志中。
- 新地图文件为 `proceduralmap.4250.20260921.289.map` 与 `.sav`，旧版为 `.288`。新蓝图数据库为 `player.blueprints.18.db`，旧 `player.blueprints.17.db` 已归档。服务器报告 `Server startup complete`、`SteamServer Connected`，RCON `serverinfo` 回报协议 `2634.289.1`；服务没有异常重启，每日重启定时器已恢复。
- Backpacks 在新档创建时报告按配置清档，并删除 7 份已清空的背包数据；运行目录剩余背包玩家文件 0 份。Kits 玩家领取数据从 1463 字节重置为 20 字节，礼包定义保留。PortableMini 玩家飞机记录已清空，召唤偏好保留。Economics 仍为 4 个账户、合计 15059.96 猫币；DailyRewards 数据文件与最终备份逐字节一致。
- 使用独立公网入口 `owalabuy.tech` 对应的实际 IP 查询 UDP 28016，A2S_INFO 收到正确服名，证明查询流量经公网转发往返。尚待玩家客户端完整登录和游戏内功能验收，尤其是礼包、商店 UI、背包与基地活动。
- 启动日志另有 Carbon 分析上报 522、Codefling vendor 404 和 Rust+ companion 连接失败；上述信息没有阻止服务与插件加载，Rust+ 功能需单独检查。
