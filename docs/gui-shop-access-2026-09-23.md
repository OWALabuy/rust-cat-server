# GUIShop 玩家访问修复（2026-09-23）

玩家无法使用 `/shop` 的原因是默认玩家组缺少 `guishop.use`。GUIShop v2.4.50 已加载；其 `/shop` 命令首先检查该权限。当前默认商店为 `Resources`，分类已启用，且没有额外分类权限要求。

已通过服务器 RCON 执行 `c.grant group default guishop.use`。再次执行返回 `Already has that permission assigned.`，确认默认组已获得权限。该权限允许普通玩家打开商店；尚未通过普通玩家客户端验证实际购买和出售流程。

## 2026-09-24 再次无法打开的修复

玩家再次反馈 `/shop` 无法打开。`carbon/logs/Carbon.Core.log` 在 01:02、01:03、12:42 记录 `GUIShop` 的 `KeyNotFoundException`：插件尝试以显示名“基础资源”索引分类字典，但运行配置中的分类键为 `Resources`。此前补齐权限不能解决这个配置错误。

已备份原运行配置到 `carbon/backups/gui-shop-config-20260924-125121.json`，将 `Resources` 分类的 `DisplayName` 从“基础资源”改为 `Resources`，使它与插件用于查询的内部键一致；其余分类显示名已与键一致，商品、价格、货币和权限未改。JSON 解析通过，`c.reload GUIShop` 后 `c.plugins` 显示 GUIShop v2.4.50 已加载，失败插件 0 个。

服主随后在游戏客户端重新输入 `/shop`，反馈界面已能打开。此项玩家端打开行为已验收；购买、出售、余额变化和满背包处理仍待验证。修复后分类标题暂为英文 `Resources`；如要恢复中文标题，应先核实上游对显示名作为内部键的多处使用方式，不能只改回显示名。
