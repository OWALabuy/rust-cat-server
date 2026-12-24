# Server Info 本地修改说明

上游插件：Server Info 0.5.9，作者 FastBurst。来源：[uMod Server Info](https://umod.org/plugins/server-info)（GNU GPL Version 3，随本目录保留 [GPL-3.0 许可](LICENSE)）。本服保留 `ServerInfo` 插件身份、`/info` 与 F1 `info` 入口，按 GPL-3.0 管理。

## 本地改动（v1.0.0）

- 移除上游旧版 `Tabs` / 翻页代码，改用三语渐进式披露指南 UI（左侧栏目 + 极简首屏 + 单列目录跳转页 `index` + 宽栏专题详情页 `detail`、入口高亮条 `QuickBar`、快捷跳转 `Links` 与返回目录键，同时向下兼容 2×2 卡片与右上角 `中文`/`EN`/`RU` 手动切换）。
- 每次绘制时读取玩家语言，`zh` 和 `ru` 开头的语言分别显示中文和俄语，其他语言使用英文。手动选择只作用于手册，并保持至断线。
- 兼容带 `GuideSections` 的双语配置，也支持外层 `settings`。俄语字段为空时回退到英文。升级时按栏目、子页 ID 和卡片标题匹配仓库模板，合并各处 `Ru` 字段，保留自定义文案、分组与可见性设置。
- 完整手册由配置提供。仍使用上游 `Tabs` 格式时，请参照下方模板将页面迁入 `GuideSections`。仅更新插件源码不会生成手册卡片。
- 进服欢迎语、品牌副标题、左下角标语（含 Linux / Proton 说明与社群信息）、底部提示条与全部指南内容均外置至 `ServerInfo.json`。
- 保留会话令牌校验、0.12s 防连点节流、死亡/断线/卸载自动清理 UI，以及按 `RequiredPlugin` 动态显隐页面。

源码：`src/third-party/server-info/ServerInfo.cs`；运行文件：`carbon/plugins/ServerInfo.cs`；配置模板：`config-templates/server-info/ServerInfo.json`。
