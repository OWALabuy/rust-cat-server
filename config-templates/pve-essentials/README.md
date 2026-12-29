# 第二批 PVE 测试配置

对应 [服务器基础配置](../../docs/ops/server-setup.md)。这是无凭据配置样例，不要直接覆盖运行配置。

- `ExtendedRecycler`、`NTeleportation`、`RestoreUponDeath` 对应 `carbon/configs/` 中同名配置（旧 `FarmTools` 已随 `PlantLink` 上线退役移除）。
- `lang/` 对应 `carbon/lang/`。中文分 `zh` 和 `zh-CN`，俄语包位于 `lang/ru/`，覆盖 Backpacks、ExtendedRecycler 和 RaidableBases（NTeleportation 已自带完整原版俄语包）。
- ExtendedRecycler 的队友开关仅在仓库适配版中有效，官方原版不包含它。
- 本目录的 `ServerInfo.json` 仅供比对旧 `Tabs` 格式。现用三语手册请合并 [GuideSections 模板](../server-info/ServerInfo.json)，沿用旧配置无法展示这些页面。
- 权限须按安装记录单独配置；这些 JSON 不包含权限数据库、玩家库存或账号标识。

## 普通铁路车厢伤害（2026-10-03）

TruePVE.train-wagons.patch.json为合并片段，不是完整配置，不可直接覆盖TruePVE.json。将rail_wagons组加入Entity Groups，将players can hurt rail_wagons加入default规则集现有rules，保留全部旧规则。组成员使用当前DLL的实际类型：TrainCar、TrainCarUnloadable、TrainCarUnloadableLoot；TrainEngine排除。允许玩家所有武器按原版伤害攻击普通车厢，车头保持原规则，装甲活动列车仍由ArmoredTrainEvent独立拦截。TruePVE不能用此组按OwnerID区分车厢，普通玩家使用或挂接的车厢也在范围内。

重载TruePVE可能使依赖它的活动结束，先安排无进行中活动的窗口。旧TrainRocketDamage已撤下，无旧命令、权限或数据迁移；无需同时运行。运行配置继续留在carbon/configs，模板只描述上述两个追加项。

## 纪念碑阻塞物伤害（2026-12-04）

`TruePVE.monument-blockers.patch.json` 为当前 resources 组的参考片段。实际合并时只向现有 members 追加 `MonumentBlocker`，保留其他成员、排除项和全部规则，不以片段覆盖整份运行配置。沿用已有 `anything can hurt resources` 规则；新增类型仍由原生抗性决定有效伤害。TruePVE 按具体类型名匹配，不因 MonumentBlocker 继承 ResourceEntity 而自动命中资源组。

## Gen2 牲畜与海鸥尸体采集

`TruePVE.gen2-corpses.patch.json` 为 `dispensers` 组的参考片段。TruePVE 按具体类名精确匹配，不会因 `LivestockCorpse`（牛/羊等牲畜尸体）和 `SeagullCorpse`（海鸥尸体）继承 `BaseCorpse` 而自动命中 `dispensers` 组，导致尸体刨完资源后扣血被拦截、长期滞留不消失。合并时仅向 `dispensers.members` 追加 `LivestockCorpse, SeagullCorpse`，保留原有成员与规则。

TruePVE 规则分组与纪念碑障碍破坏规则说明见 [服务器基础配置](../../docs/ops/server-setup.md)。
