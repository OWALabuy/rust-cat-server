# Server Info 本地修改说明

上游插件：Server Info 0.5.9，作者 FastBurst。来源：[uMod Server Info](https://umod.org/plugins/server-info)。2026-10-01 查阅该上游页面明确列出 GNU GPL Version 3，随本目录保留 [GPL-3.0 许可](LICENSE)。本服版本为基于上游的修改版，不宣称整个插件独立原创。

## 本地改动

- 早期改动：玩家连接时按语言发送欢迎语；默认中文/英文标签；修复正文、页签命令与区域格式问题。
- 2026-10-01，0.6.0：在既有 ServerInfo 上增加玩家指南布局、七栏目录、四块内容卡片、活动二级入口和保持位置的中英切换。保留 `/info`、F1 `info`、ServerInfo 插件身份及 `/menu` 的指南依赖。
- `GuideSections` 为空时保留上游固定标签作为兼容路径；本服运行配置迁移保留现有五页（含称号页）作回退内容。新指南不显示旧标签正文。
- 按玩家与会话令牌校验目录/页面白名单，拒绝过期和越权按钮；关闭、死亡、断线、重载清理指南 UI。指南不代跑业务命令，不写奖励、物品、货币或活动数据。
- 移除当前欢迎语中的测试服称呼。语言偏好只保留本次连接，仍不强制进服弹窗。

修改后的源码：`src/third-party/server-info/ServerInfo.cs`；运行文件：`carbon/plugins/ServerInfo.cs`。内容示例在 `config-templates/server-info/ServerInfo.json`。更新上游时需重新合并本地改动，比较运行文件并验证热加载。

本服新增布局及文案由本次需求实现，不复制商业插件代码、图片或素材；源码改动仍作为上游适配按 GPL-3.0 管理。
