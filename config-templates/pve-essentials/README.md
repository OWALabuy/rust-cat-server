# 第二批 PVE 测试配置

对应 [安装记录](../../docs/pve-essentials-install.md)。这是 2026-09-22 安装采用的无凭据样例，目标版本见插件清单；省略字段由该版本插件补默认值。不要直接覆盖其他任务后来修改的运行配置。

- 五个 JSON 对应 `carbon/configs/` 中同名文件。
- `lang/` 对应 `carbon/lang/`；中文资源适配 `zh` 和 `zh-CN`。
- ExtendedRecycler 的队友开关仅在仓库适配版中有效，官方原版不包含它。
- ServerInfo 是中英说明页，具体数值若调整，应同步更新说明文字。
- 权限须按安装记录单独配置；这些 JSON 不包含权限数据库、玩家库存或账号标识。

## 普通铁路车厢伤害（2026-10-03）

TruePVE.train-wagons.patch.json为合并片段，不是完整配置，不可直接覆盖TruePVE.json。将rail_wagons组加入Entity Groups，将players can hurt rail_wagons加入default规则集现有rules，保留全部旧规则。组成员使用当前DLL的实际类型：TrainCar、TrainCarUnloadable、TrainCarUnloadableLoot；TrainEngine排除。允许玩家所有武器按原版伤害攻击普通车厢，车头保持原规则，装甲活动列车仍由ArmoredTrainEvent独立拦截。TruePVE不能用此组按OwnerID区分车厢，普通玩家使用或挂接的车厢也在范围内。

重载TruePVE可能使依赖它的活动结束，先安排无进行中活动的窗口。旧TrainRocketDamage已撤下，无旧命令、权限或数据迁移；无需同时运行。运行配置继续留在carbon/configs，模板只描述上述两个追加项。

## 纪念碑阻塞物伤害（2026-12-04）

`TruePVE.monument-blockers.patch.json` 为当前 resources 组的参考片段。实际合并时只向现有 members 追加 `MonumentBlocker`，保留其他成员、排除项和全部规则，不以片段覆盖整份运行配置。沿用已有 `anything can hurt resources` 规则；新增类型仍由原生抗性决定有效伤害。TruePVE 按具体类型名匹配，不因 MonumentBlocker 继承 ResourceEntity 而自动命中资源组。

本次已保存配置并在线更新单个分组、清除分组缓存，未卸载 TruePVE；实际规则检查和临时维护工具清理见[修复记录](../../docs/monument-blockers-fix-2026-12-04.md)。后续常规重载/启动会从文件读取新增成员，实际爆炸破障仍需玩家验证。
