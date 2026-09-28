# TankChallenge 来源与当前边界

本服玩家召唤坦克活动的独立实现，策划见 `docs/design/36-player-tank-challenge.md`。未使用商业插件代码或素材。

设计参考本服 `HeliChallenge` 的分档召唤与归属方案。当前原型局部沿用本服 `MobileEventCombat` 的实例级 Harmony 管理、禁用原生科学家阶段及伤害触发器的处理模式。未复制 Rust 反编译源码；离线检查本机程序集确认 API 和副作用，通过原生 `BradleyAPC.DoPhysicsMove` 驱动轮组。

0.1.0 是默认关闭的管理员隔离行走原型：无正式烟、经济、战斗、科学家或战利品。仅重写登记测试实例的物理更新，原生坦克及其他活动坦克不被本插件接管。没有部署或游戏内验收；编译和图搜索测试不能证明 Unity 行驶及多人保护行为。
