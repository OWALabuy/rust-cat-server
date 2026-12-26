# Infinite Vending Stock 本服适配

上游作者字段 Rustic，上游版本 1.0.3；本服适配版本现为 1.0.6。免费插件，采用 GPL-3.0-or-later；完整许可见 [GPL-3.0](../../licenses/GPL-3.0.txt)。本插件为上游适配，不是本服原创。

- 官方说明：https://umod.org/plugins/infinite-vending-stock
- 下载来源：https://umod.org/plugins/InfiniteVendingStock.cs
- 下载日期：2026-10-01
- 原下载 SHA-256：`fe80f29c3ba0e78ba32572eeb7a9fff3b5fb8c0200fcdd49d9e700155bedc9c9`
- 初次适配 1.0.3 SHA-256：`6b486bcf9715e7b48d8fd246284f9ee0786d2313b5c807aa60243ef6487e7bac`
- 适配 1.0.4 SHA-256：`747083843d4cc379c78d152c2cd895dc6404d293b32b00770aae772af1eeb5e4`
- 适配 1.0.5 SHA-256：`e2c3c029f7c7737590fdd4a9088987c126737c4b3297b96a8d158bf8d0f6eec5`
- 当前适配 1.0.6 SHA-256：`3ef35f5ed68a6b89eea8830e6078fad12de8053d116797ed04acd7a209d65a44`

2026-10-01 服主授权按原版部署，仅处理自重载。唯一行为修改是删除 `OnServerInitialized` 中的 `server.Command("o.reload InfiniteVendingStock")`，防止初始化主动再次加载自身。保留原作者、版本与其余代码；额外添加来源、许可和修改说明注释，统一为 LF 换行。没有运行原版自重载实验，不能声称现场已经出现循环。

初次部署保留原版全部范围与限制：加载时将全部 NPCVendingMachine 的已有库存物品设为 100 万，交易钩子下一 tick 补回；排除 RentableShopVendingMachine。不增加安全区筛选、缺失物品重建、新实体钩子、卸载恢复或交易加速。没有新增玩家权限、命令、数据文件或配置。

解决玩家缺货及等待补货问题，涉及便利减负和成长经济：NPC 收购及商品供应吞吐量增加，废料来源可能加快；未调整交易单价或原生扣费流程。服主已明确接受原版范围。

功能与基线见 [日常活动与 QoL](../../../docs/systems/daily-and-qol.md)。

## 2026-10-03 补货修复（本服 1.0.4）

服主报告补货慢并授权修复。继续保留 Rustic 作者字段和 GPL-3.0-or-later 许可，新增代码为本服对上游的适配。保留已有库存补到 100 万、NPC 范围及租赁售货机排除；不改售价、原生动态价格规则、扣费或购买等待。

移除未使用引用；使用 NPC 实例登记，在初始化扫描和实体生成后延迟 2 秒补货，以避开原生延迟安装商品；每 5 秒仅检查登记的 NPC，修复后续库存重置，不反复扫描全服实体。实体销毁移出登记，卸载清空并停止迟到回调。交易钩子下一 tick 补货保留并使用 VendingMachine 参数覆盖 NPC 派生类型。

补回消失的库存仅依据实际安装的 sellOrders，不能使用可选商品池 vendingOrders；蓝图按目标物品识别，普通物品按原生皮肤匹配规则识别，满容器时删除未入库的新物品并允许下轮重试。仅变化时刷新库存展示。原版无卸载库存恢复的限制仍存在，未新增玩家权限、配置、持久化数据或玩家命令。

## 2026-12-26 防套利排除与外置配置（本服 1.0.5 ~ 1.0.6）

针对水井商人、流动商人、强盗营地黑市、深海浮城随机商贩及前哨部分装备在无限库存下与 `/shop` 回收价形成废料倒卖或分解套利的问题，新增外置配置 `InfiniteVendingStock.json`（模板见 `config-templates/infinite-vending-stock/InfiniteVendingStock.json`）：按售货机 Prefab/店名关键词、商品短名关键词以及 `ExcludeDeepSea`（深海区域整区排除，判定 `DeepSeaManager.IsInsideDeepSea` 并带地图边界兜底）排除不该无限补货的商贩与商品（含 `tactical.gloves`），加载时自动将已被补到 100 万的排除项库存压回正常上限（默认 `10`），并增加管理员诊断命令 `vendingstock.audit`。继续保留 Rustic 作者字段与 GPL-3.0-or-later 许可。
