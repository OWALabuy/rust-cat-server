# 炉具升级配置

插件源码：[FurnaceProgression.cs](../../src/plugins/FurnaceProgression.cs)。当前模板默认关闭，所有升级档位为空；先完成代码验证，再讨论并填写正式数值。没有自动部署或运行配置修改。

2026-10-24 已新增独立的 [FurnaceProgression.proposal.json](FurnaceProgression.proposal.json)，仍为 `Enabled=false`，未获数值确认。最新修订已按服主反馈撤回掏空库存的费用强度，小炉明显低于大炉，支持多台并行烧炭；三项全满猫币小炉 295、大炉 1,760、炼油机 515，木头分别 31,000/170,000/59,000。仍只收木/石/碎片/高金，不收废料或零件。原 [FurnaceProgression.json](FurnaceProgression.json) 空模板保持原样。定价与逐档表见[48 号提案](../../docs/design/48-furnace-upgrade-economy.md)，来源见[经济快照](economy-evidence-2026-10-24.json)；用 `python3 tools/model-furnace-economy.py` 可重算，不修改运行端。

`Facilities` 分别配置 `furnace`、`furnace.large`、`small.oil.refinery`。每种设施的 `Tracks` 必须包含 `Speed`、`Output`、`Charcoal`，每条是按升级顺序排列的数组，不规定必须为 3 级。大炉和炼油器也显式填写自己的费用，不在代码中默认为小炉的两倍。

每档字段：

| 字段 | 含义 |
| --- | --- |
| `Id` | 本路线内稳定且唯一的等级标识，最多 32 字符 |
| `Multiplier` | 相对设施原版基准的倍率，大于 1、单调不减，最多 4 位小数 |
| `Coins` | 本次升级的猫币费用，非负、最多两位小数 |
| `Materials` | 最多 3 种材料，每种填写 `Shortname`、正整数 `Amount`，可选中文 `DisplayName` |

当前提案按现服木头/石头/碎片每格 10,000、高金每格 1,000 计算，合堆后各档最少材料占格数，小炉最多 3、大炉 9、炼油机 4；堆叠改变时先重算。

材料只扣主背包里的普通原版物品，不扣带名字、皮肤或额外数据的物品。允许仅猫币或仅材料收费，但不能同时为零。材料必须存在于当前服务端物品定义；重复材料、重复等级标识、非法倍率和空的启用路线会拒绝加载，不回退成免费升级。

`Enabled=true` 前需明确配置三类设施的三条路线。首次缺少运行配置时，插件只生成关闭且空档位的结构，不在 C# 中内置费用、材料或倍率。此模板不是已批准的数值方案。

改费用后重载插件，新支付读取新配置；支付过程中使用已冻结的报价。已付升级按记录保存效果，不能通过改配置追扣差价或重复收材料。已购买的 `Id` 和 `Multiplier` 不得直接删除或改写；此类玩法调整需要另做明确迁移，当前代码会拒绝不一致配置。追加等级和修改费用不需要重新编译。

`InteractionDistance` 是操作范围，`MaximumQueuedCommands` 是主线程指令队列上限。数量与耗时保护属于实现约束，不是猫币、材料或倍率的隐式默认值。

验证：

```sh
python3 tools/test-furnace-progression.py
python3 tools/preview-furnace-progression.py --png /tmp/furnace-progression-ui.png
```

测试可用 `--dotnet /path/to/dotnet` 指定 .NET 8 SDK。不会热加载或访问玩家账户；支付行为使用合成费用与临时文件，另读取关闭的提案做生产配置验证；不会写回启用提案，不代表数值已获确认。
