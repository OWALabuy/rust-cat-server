# MobileEventRewards 来源与范围

2026-09-26。独立实现本服已确认的汽车队/列车通关稀有奖励，不读取或复制商业插件源码、配置或素材。

复用本服 OilRigCards 的 `IsReady`/`CreateCard` 与 HeliChallenge 的 `IsRewardReady`/`CreateSignal` 接口，保持已存在的卡片和信号弹身份，不另造皮肤或物品。概率和按场次结算来自服主已确认的[活动策划](../../docs/design/32-armored-train-and-convoy.md)。每场独立卡/烟抽取、最多各一件，不按箱数重抽。

账本先记录抽奖与发放意图，再放入主箱；重复调用不重复发放。同步失败撤回本次尚未开放的物品，模糊中断保留不可重发的记录，交由活动维护处理。该插件没有玩家命令、商店、野外箱钩子或定时奖励，不改变其他来源掉率。实际游戏物品接口由本地 Rust/Carbon 程序集核验。
