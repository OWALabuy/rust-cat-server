# Backpacks 本地兼容修改

- 上游：WhiteThunder / LaserHydra，[uMod Backpacks](https://umod.org/plugins/backpacks)，当前版本 3.17.9。
- 许可：上游页面标注 MIT License，许可证正文见同目录 `LICENSE`。保留上游作者与版本标识。
- 历史本地修改：3.17.7 适配 2026-10-01 Rust 更新后 `ItemContainer.onItemAddedRemoved` 的第三个 `BasePlayer` 参数，未改变回调逻辑。
- 2026-11-06 更新为 uMod 原版3.17.9，已包含上述回调适配，并适配新版 NPC 对话与按实体/槽位存储图片和音频的接口。当前源码与本轮下载的上游正文一致，保留此既有目录以维持源码历史；不将上游修复标为本服原创。
- 运行目标：`carbon/plugins/Backpacks.cs`。技术加载、清档规则与普通玩家背包/图片物品往返验收状态见[本次更新记录](../../../docs/wipe-update-2026-11-06.md)。部署哈希见[更新清单](../../../manifests/update-2026-11-06.json)。
