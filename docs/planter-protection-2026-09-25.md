# 种植盆保护事件与修复

日期：2026-09-25（Asia/Shanghai）。玩家反馈：没有领地建造权限的人能够在家中种植盆播种并收获。

## 原因

- 运行中的 `carbon/configs/TruePVE.json` 将 `Configuration Options → Loot → Prevent non-ally from looting planters` 设为 `false`。该开关关闭时，TruePVE 不订阅播种、收获、取克隆的相关钩子。规则矩阵主要管实体伤害，不代替使用交互权限。
- `PreventLooting` 保护容器访问等行为，未提供种植盆播种、收获钩子。`PlantAura` 的自动操作有独立的本人/队友及建造权限检查，但无法限制玩家手动操作。

## 运行变更

- 将运行配置的该开关改为 `true`，修改前文件保存在忽略目录 `carbon/backups/TruePVE-before-planter-protection-20260925-001932.json`。未修改 TruePVE 上游源码或其他插件。
- RCON 执行 `c.reload TruePVE`；随后 `c.plugins` 显示 TruePVE 2.4.4 已加载，failed plugins 为 0。
- TruePVE 2.4.4 的检查要求种植盆有玩家 OwnerID；有对应工具柜时，授权玩家可以操作，未授权者被拒绝。`CanUsePlanterBox` 返回 true 的其他插件也可放行；当前搜索已装插件源码未发现此覆写。不可见管理模式有配置旁路。没有工具柜的盆也会被拒绝，包括主人；因此常规农田应位于工具柜覆盖内。

## 待实机验证

用两个普通玩家账号分别测试主人/队友、已授权但非队友、未授权陌生人的手动播种、成熟收获、取克隆和 PlantAura；还需确认无工具柜、覆盖边缘及工具柜授权被撤销后的行为。当前仅完成配置、源码检查和插件重载，不能将交互验收记为通过。
