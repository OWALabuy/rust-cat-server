# Extended Recycler 本服适配说明

- **上游信息**：The Friendly Chap / Orange，版本 `1.2.8`，MIT 许可证（完整版权与许可声明保留于源码顶部）。
  - 项目页：https://umod.org/plugins/extended-recycler
  - 原始下载：https://umod.org/plugins/ExtendedRecycler.cs
  - 原始 SHA-256：`fd47cfb4d881dd0d69afaf3489976270aa3c6d2fe345eaf8fc587618ff613c65`

## 本服修改摘要

- **队友锤击回收**：新增 `4. Allow owner teammates to pickup` 配置开关，在保留领地柜建造权限与物主校验的前提下，允许放置者所在原生 Rust 队伍成员锤击收回个人分解机。
- **商店物品提供者接口**：新增 `CreateShopItem`、`IsShopItem`、`GetShopDisplayName` 与管理员只读状态命令 `recycler.status`，供 `GUIShop` 购买与核验个人分解机物品（不消耗制作额度，不改变分解产出）。
- **多语言归一**：将 `ru*` 与 `zh*` 地区码归一，按请求者语言返回回收限制、制作材料与额度提示；俄语词条见 [ExtendedRecycler.json](../../../config-templates/pve-essentials/lang/ru/ExtendedRecycler.json)。
- **生命周期与存档保护**：
  - `Unload()` 使用 `try/finally` 无条件销毁所有存活 `ExtendedRecyclerComponent`（停止 `CheckGround` 定时调用，防止热重载组件叠层），仅在 `originalRecyclerProtection` 非空时恢复保护属性并始终执行存档。
  - `LoadData()` / `SaveData()` 实现 `ExistsDatafile` 三态校验与 `_dataLoadFailed` 硬写锁，防止反序列化失败覆盖原存档；`LoadConfig()` 解析异常时置位 `_configLoadFailed`，不覆盖损坏配置文件。
  - `CanCraft()` 对 `ItemManager.FindItemDefinition` 做空值保护，防止无效配方短名触发空引用异常。
