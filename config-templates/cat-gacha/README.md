# CatGacha 配置模板

- 部署位置：`carbon/configs/CatGacha.json`
- 玩家命令：`/gacha`（同时接入 `/menu` 左栏与 `/info` 指南）
- 管理命令：`gacha.status`、`gacha.resetdaily <steamId|all>`、`gacha.setjackpot <amount>`
- 每日软限制重置：每日 `05:00`（UTC+8），与 `DailyRewards`、`CatOrders` 对齐；超出 `DailySoftLimit` 后取消十连 9 折并按 `OverSoftLimitPriceMultiplier` 加收调节税，达到 `DailyHardLimit` 封顶。
- 全部奖池条目、权重、单价、折扣、保底阈值与全服 Jackpot 参数均可在 JSON 中热改生效，无需重编译源码。
