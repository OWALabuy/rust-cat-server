# Backpacks 本地兼容修改

- 上游：WhiteThunder / LaserHydra，[uMod Backpacks](https://umod.org/plugins/backpacks)，版本 3.17.7。
- 许可：上游页面标注 MIT License，许可证正文见同目录 `LICENSE`。保留上游作者与版本标识。
- 本地修改：适配 2026-10-01 Rust 更新后 `ItemContainer.onItemAddedRemoved` 的第三个 `BasePlayer` 参数。背包容器与玩家库存的两个回调均只更新委托签名，不改变原有逻辑。
- 运行目标：`carbon/plugins/Backpacks.cs`。首次启动新档时上游 3.17.7 因 CS0029 未加载；修复后需核实插件重新加载、清档规则、玩家背包数据及失败插件数。
