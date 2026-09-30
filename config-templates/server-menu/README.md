# 服务器操作菜单

源码：[ServerMenu.cs](../../src/plugins/ServerMenu.cs)。设计：[操作菜单 V1](../../docs/design/16-server-info-portal.md)。交付状态见[开发与部署记录](../../docs/server-menu-deployment-2026-09-30.md)。

- `/menu`：打开／关闭菜单；F1 的 `menu` 也可使用。
- `/menu button`：隐藏／显示右上角小入口，偏好仅保留本次连接。
- 自愿快捷键示例：在 F1 输入 `bind f6 menu`，仅选用本人未占用的键。
- 飞机设置：输入 1～3600 整数秒，结束输入后保存；恢复默认由 PortableMini 原流程处理。
- `servermenu.status`：只允许服务端／RCON，只输出开关、依赖加载与面板数量，不输出玩家账户。

模板启用六项首版能力。功能开关只是菜单显示／操作的开关，不能授予商店权限、启用被禁用的飞机或发奖。实际可用性还取决于运行依赖与原插件的规则。第三方入口当前适配已核实的 `/shop`、`/kit`、`/info`；若原插件命令改名，需同步修改白名单适配，不向配置开放任意管理命令。

真实配置留在 `carbon/configs/ServerMenu.json`。`EntryAnchor`、`EntryOffsetMin`、`EntryOffsetMax` 使用两项有限数字，默认在右上角；只在玩家已有原生鼠标或打开聊天／背包等可交互状态下尝试点小入口，其他情况使用 `/menu` 或自愿快捷键。插件不会在正常移动时主动抢鼠标。

模板不替代真实配置，后续更新不得直接覆盖运行端调整。回退停用 ServerMenu 即可保留所有原命令；PortableMini／DailyRewards 的菜单接口可保留，无额外发奖或飞机数据。
