# Server Info 本地修改说明

上游插件：Server Info 0.5.9，作者 FastBurst。来源：[uMod Server Info](https://umod.org/plugins/server-info)（GNU GPL Version 3，随本目录保留 [GPL-3.0 许可](LICENSE)）。本服保留 `ServerInfo` 插件身份、`/info` 与 F1 `info` 入口，按 GPL-3.0 管理。

## 本地改动（v1.0.0）

- 移除上游旧版 `Tabs` / 翻页代码，仅保留现代双语结构化指南 UI（左侧栏目 + 子页标签 + 2×2 卡片 + 右上角 `中文`/`EN` 手动切换）。
- 客户端语言以 `zh` 开头自动展示中文，其余语言一律展示英文；手动切换偏好在本次连接内保持。
- 进服欢迎语、品牌副标题、左下角标语（含 Linux / Proton 说明与社群信息）、底部提示条与全部指南内容均外置至 `ServerInfo.json`。
- 保留会话令牌校验、0.12s 防连点节流、死亡/断线/卸载自动清理 UI，以及按 `RequiredPlugin` 动态显隐页面。

源码：`src/third-party/server-info/ServerInfo.cs`；运行文件：`carbon/plugins/ServerInfo.cs`；配置模板：`config-templates/server-info/ServerInfo.json`。
