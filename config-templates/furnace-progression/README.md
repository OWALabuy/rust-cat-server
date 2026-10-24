# 炉具升级配置

插件源码：[FurnaceProgression.cs](../../src/plugins/FurnaceProgression.cs)。2026-10-24 服主确认完整曲线并要求上线，正式 [FurnaceProgression.json](FurnaceProgression.json) 已填入三类设施共 27 档。模板保留 `Enabled=false` 供主动导入，实际运行 `carbon/configs/FurnaceProgression.json` 已设为 `true`；C# 首次生成配置仍为空且关闭，数值不写入代码。

已确认三项全满猫币小炉 295、大炉 1,760、炼油机 515，木头分别 31,000/170,000/59,000；其它材料见[完整曲线](../../docs/design/48-furnace-upgrade-economy.md)。不收废料或零件。[旧提案文件](FurnaceProgression.proposal.json) 保留同一曲线的讨论快照，不作为部署入口。来源见[经济快照](economy-evidence-2026-10-24.json)，用 `python3 tools/model-furnace-economy.py` 重算正式模板；部署及游戏内验收分别记录在[开发交付](../../docs/furnace-progression-development-2026-10-24.md)。

`Facilities` 分别配置 `furnace`、`furnace.large`、`small.oil.refinery`。每种设施的 `Tracks` 必须包含 `Speed`、`Output`、`Charcoal`，每条是按升级顺序排列的数组，不规定必须为 3 级。大炉和炼油器也显式填写自己的费用，不在代码中默认为小炉的两倍。

每档字段：

| 字段 | 含义 |
| --- | --- |
| `Id` | 本路线内稳定且唯一的等级标识，最多 32 字符 |
| `Multiplier` | 相对设施原版基准的倍率，大于 1、单调不减，最多 4 位小数 |
| `Coins` | 本次升级的猫币费用，非负、最多两位小数 |
| `Materials` | 最多 3 种材料，每种填写 `Shortname`、正整数 `Amount`，可选中文 `DisplayName` |

当前曲线按现服木头/石头/碎片每格 10,000、高金每格 1,000 计算，合堆后各档最少材料占格数，小炉最多 3、大炉 9、炼油机 4；堆叠改变时先重算。

所有者或 Rust 原生队友可升级，仍需建筑授权及既有访问保护；每次扣实际操作人的猫币和主背包材料，不改变设施归属。

材料只扣主背包里的普通原版物品，不扣带名字、皮肤或额外数据的物品。允许仅猫币或仅材料收费，但不能同时为零。材料必须存在于当前服务端物品定义；重复材料、重复等级标识、非法倍率和空的启用路线会拒绝加载，不回退成免费升级。

`Enabled=true` 前需明确配置三类设施的三条路线。首次缺少运行配置时，插件只生成关闭且空档位的结构，不在 C# 中内置费用、材料或倍率。模板中的 27 档已获确认，启用状态按目标环境主动设置。

改费用后重载插件，新支付读取新配置；支付过程中使用已冻结的报价。已付升级按记录保存效果，不能通过改配置追扣差价或重复收材料。已购买的 `Id` 和 `Multiplier` 不得直接删除或改写；此类玩法调整需要另做明确迁移，当前代码会拒绝不一致配置。追加等级和修改费用不需要重新编译。

`InteractionDistance` 是操作范围，`MaximumQueuedCommands` 是主线程指令队列上限。数量与耗时保护属于实现约束，不是猫币、材料或倍率的隐式默认值。

验证：

```sh
python3 tools/test-furnace-progression.py
python3 tools/test-furnace-ui.py
python3 tools/test-furnace-native-contracts.py
python3 tools/preview-furnace-progression.py --png /tmp/furnace-progression-ui.png
```

测试可用 `--dotnet /path/to/dotnet` 指定 .NET 8 SDK。不会热加载或访问玩家账户；支付行为使用合成费用与临时文件，另读取关闭的正式模板做生产配置验证，不写回启用状态；技术测试不等于游戏内验收。

0.2.0 的界面和玩家提示使用语言表，支持 en/zh/zh-CN，跟随 Oxide/Carbon 玩家语言；服务器默认语言未改。运行语言文件由插件注册，管理员可按标准语言目录编辑。费用材料使用原生物品图标和数量，`DisplayName` 不再作为界面长费用串。

0.2.1 支持工业大炉原生物品/prefab `industrial.furnace.large`，统一读取 `furnace.large` 的曲线，不新增第四套费用。工业炉拾取/普通拆除保留工业物品类型与升级数据；电炉不在本插件范围。0.2.0 的按钮 payload 曾触发客户端 AddUI 闪退，已改用官方 CUI 父子结构，详见部署记录。

0.2.2 修正同种矿左侧串行扣除：所有有效输入堆独立推进，均分整炉总加工时间，旧聚合进度守恒迁移一次。级数、猫币、材料与倍率不变，详见开发记录。
