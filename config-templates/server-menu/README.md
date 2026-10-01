# 服务器操作菜单

源码：[ServerMenu.cs](../../src/plugins/ServerMenu.cs)。设计：[操作菜单 V1](../../docs/design/16-server-info-portal.md)。交付状态见[首次开发与部署记录](../../docs/server-menu-deployment-2026-09-30.md)及[持久化、人数与转账更新](../../docs/server-menu-update-2026-10-01.md)。

- `/menu`：打开／关闭菜单；F1 的 `menu` 也可使用。
- `/menu button`：隐藏／显示右上角小入口，偏好保存成功后跨重连、重载、重启和地图清档保留；保存失败保持原状态。
- 自愿快捷键示例：在 F1 输入 `bind f6 menu`，仅选用本人未占用的键。
- 飞机设置：输入 1～3600 整数秒，结束输入后保存；恢复默认由 PortableMini 原流程处理。
- `servermenu.status`：只允许服务端／RCON，只输出开关、依赖加载与面板数量，不输出玩家账户。

菜单顶部显示在线真人玩家及离线睡眠玩家实体数量，打开／刷新时更新；不会将在线但正在睡眠的玩家重复计入离线，也不是历史注册玩家总数。

“转账”入口位于本人余额旁，选择在线玩家 → 输入金额 → 核对收款人和金额 → 确认。仅从本人已有余额扣除，无手续费、不允许透支，支持最多两位小数。`Transfer` 开关控制入口，普通玩家需 `servermenu.transfer`；不需要也不授予 `economics.transfer`、充值或管理员改余额权限。

模板启用六项首版能力及转账。功能开关只是菜单显示／操作的开关，不能授予商店权限、启用被禁用的飞机或发奖。实际可用性还取决于运行依赖与原插件的规则。第三方入口当前适配已核实的 `/shop`、`/kit`、`/info`；若原插件命令改名，需同步修改白名单适配，不向配置开放任意管理命令。

真实配置留在 `carbon/configs/ServerMenu.json`。`EntryAnchor`、`EntryOffsetMin`、`EntryOffsetMax` 使用两项有限数字，默认在右上角；只在玩家已有原生鼠标或打开聊天／背包等可交互状态下尝试点小入口，其他情况使用 `/menu` 或自愿快捷键。插件不会在正常移动时主动抢鼠标。

模板不替代真实配置，后续更新不得直接覆盖运行端调整。回退停用 ServerMenu 即可保留所有原命令；PortableMini／DailyRewards 的菜单接口可保留，无额外发奖或飞机数据。

持久化数据在 `carbon/data/ServerMenu.json`，包含隐藏入口的玩家偏好与菜单转账意图／回执，含玩家标识，不能提交 Git 或公开。旧版未保存的隐藏状态无法恢复，新版切换后开始记录。清档保留偏好；猫币清档仍由 Economics 配置决定。

转账适配当前 Economics 3.9.2 的 `Transfer` API、`OnServerSave` 保存钩子与 `Balances` 数据格式。确认前读取余额和接收上限；先原子保存意图，再调用原接口，正常成功还要保存 Economics 并只读核对双方持久化余额。菜单不直接写 Economics 账户文件。经济上游升级或账户格式改变须先验证此适配。金额及余额不超过 9,999,999,999.99，避免 double／decimal 转换失去分币精度；这是数值安全边界，不是新增经营限额。

异常管理仅限服务端／RCON：`servermenu.transfers` 列待核对记录；核实 Economics 交易日志、双方余额及存档后，使用 `servermenu.transferresolve <完整编号> settled|cancelled` 关闭核对。该命令只修改回执状态，不动余额、不补发、不退款。核对关闭前双方不能再经菜单转账。不能凭失败提示直接选 cancelled，部分执行也必须核实实际资金去向。菜单历史保留最近约 500 条结案记录及全部未结案记录；不要删除数据文件来解锁账户。
