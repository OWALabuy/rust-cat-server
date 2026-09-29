# 武直与坦克逐档冷却改为 15 分钟

服主于 2026-09-29 决定把两项活动的每人每档召唤冷却从 3600 秒缩短至 900 秒，帮助在线时间有限的玩家重复参与 PVE 挑战。冷却仍从成功召唤开始，不改烟的取得成本、各档掉落、最大并发，也不改未击落武直及坦克整场的一小时寿命。较高频率会增加烟消耗及奖励供给，经济专项应据实重新观察。

运行配置 `carbon/configs/HeliChallenge.json` 和 `carbon/configs/TankChallenge.json` 已只改各自的 `Cooldown ... seconds` 一项；相应模板在 `config-templates/heli-challenge/HeliChallenge.json` 与 `config-templates/tank-challenge/TankChallenge.json`。源码的缺省值也改为 900，但玩家以后只需修改配置项。现有 3600 秒冷却记录由一次性迁移缩短 2700 秒，保留原成功召唤起点，并在数据中打迁移标记，避免重载重复缩短。原运行配置和账本备份在 `carbon/backups/challenge-cooldown-before-15m-20260929-192721/`，不入库。

武直部署时 `helichallenge.status` 为 active=0，源码和运行副本已同步，Carbon 重新加载成功、ready=true、失败插件数 0，数据迁移标记已持久化。坦克部署时尚有一场进行中；热重载会触发中断退款，因此先等该场自然完成。19:31:13 日志记录挑战完成，随后在 active=0、ownedEntities=0 时同步运行源码。19:31:40 Carbon 加载成功；`tankchallenge.status` 为 ready=true、enabled=true、active=0、pendingRefunds=0，失败插件数 0。新账本迁移标记已持久化，原有逐档记录剩余时间已按 15 分钟窗口缩短。两项运行配置和源码现在均已生效。

游戏内仍需普通玩家验证：同档成功召唤后 15 分钟可再次投烟，14 分钟时拒绝；不同档相互独立；已开启场次与战利品归属不受改动；系统失败退烟仍撤销相应冷却；一小时退场规则不变。
