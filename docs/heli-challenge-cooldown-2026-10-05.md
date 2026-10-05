# 武直逐档冷却改为 1 分钟

服主于 2026-10-05 决定把武直挑战的每人每档召唤冷却从 900 秒缩短至 60 秒，进一步提高在线时间有限的玩家重复参与 PVE 挑战的频率。冷却仍从成功召唤开始，不改烟的取得成本、各档掉落、最大并发，也不改未击落武直整场的一小时寿命。更高频率会进一步增加烟消耗及奖励供给，经济专项应据实继续观察。

运行配置 `carbon/configs/HeliChallenge.json` 与模板 `config-templates/heli-challenge/HeliChallenge.json` 均只改 `Cooldown per player per tier in seconds` 一项（900→60），其余字段未动。源码缺省值同步改为 60、版本升至 0.2.10，玩家以后只需修改配置项。现有 900 秒冷却记录由一次性迁移缩短 840 秒，保留原成功召唤起点，并在数据中打迁移标记 `CooldownReduced20261005`，避免重载重复缩短。本次为单值可逆变更，未另建 pre-change 备份目录；回滚即把配置改回 900（模板旧值在 Git 历史中），迁移已由标记守卫不会重复触发。

部署：确认 `helichallenge.status` 为 active=0、trackedLoot=3 后复制 v0.2.10 到运行目录并 `c.reload HeliChallenge`。重载返回 v0.2.10，`helichallenge.status` 为 ready=True、enabled=True、active=0/8，`c.plugins` 失败插件数 0；数据中迁移标记已持久化，两条逐档记录已按 60 秒窗口缩短。未进行玩家身份实机验收。

游戏内仍需普通玩家验证：同档成功召唤后 1 分钟可再次投烟、59 秒时拒绝；不同档相互独立；已开启场次与战利品归属不受改动；系统失败退烟仍撤销相应冷却；一小时退场规则不变。
