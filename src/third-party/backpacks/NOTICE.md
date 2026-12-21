# Backpacks 本地兼容修改

- 上游：WhiteThunder / LaserHydra，[uMod Backpacks](https://umod.org/plugins/backpacks)，当前版本 3.17.9。
- 许可：上游页面标注 MIT License，许可证正文见同目录 `LICENSE`。保留上游作者与版本标识。
- 历史本地修改：3.17.7 适配 2026-10-01 Rust 更新后 `ItemContainer.onItemAddedRemoved` 的第三个 `BasePlayer` 参数，未改变回调逻辑。
- 2026-11-06 更新为 uMod 原版3.17.9，已包含上述回调适配，并适配新版 NPC 对话与按实体/槽位存储图片和音频的接口。此版本作为本服继续维护的基线。
- 运行目标：`carbon/plugins/Backpacks.cs`。部署哈希见 [更新清单](../../../manifests/update-2026-11-06.json)，清档规则见 [清档手册](../../../docs/ops/wipe-guide.md)。
- 本服语言适配将俄语地区码归入 `ru`，语言包见 [ru/Backpacks.json](../../../config-templates/pve-essentials/lang/ru/Backpacks.json)。背包容量调整被禁用时，提示补传目标玩家和输入值。掉落背包使用全员可见的三语标签。原有命令参数、权限及存档保持兼容。
