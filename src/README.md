# 插件源码与来源

2026-09-23：LocalLab 已从运行目录移除，`plugins/LocalLab.cs` 仅为历史源码。修改后的 Server Info 源码见 [server-info](third-party/server-info/NOTICE.md)。

## 公共设施自动维护

[PublicUtilities.cs](plugins/PublicUtilities.cs) 0.1.0 为本服独立实现，使用原生模拟保险丝和水箱压力接口维持公共供电、供水，不生成维护物品；功能与配置示例见 [日常活动与 QoL](../docs/systems/daily-and-qol.md) 及 [配置示例](../config-templates/public-utilities/README.md)。

## 初始源码快照

- `plugins/LocalLab.cs`：本地 Carbon 热加载验证插件，原文件作者字段为 Codex。
- `plugins/KittyRaidExtensions.cs`：本服突袭购买、难度池、私有区域扩展；原文件声明 GPL-3.0-or-later，保留原样。
- `third-party/raidable-bases/RaidableBases.cs`：运行目录中已经修改的 RaidableBases，现带 Kitty bridge v6 接口。它不是原版上游文件；单独保留，避免只保存扩展而丢掉所依赖的桥接实现。

快照的来源路径、版本和 SHA-256 见 [本地清单](../manifests/plugins.local.json)。这里记录文件来源，不代表本轮重新编译或实测。

KittyRaidExtensions 依赖 RaidableBases 的 `KittyApiVersion`、`KittySpawn` 等接口以及 Economics；普通上游 RaidableBases 不能假定直接替代这份适配版。

## 许可与待补材料

这两份突袭相关源码原本就有 GPL-3.0-or-later 声明；保持原许可不变，GNU GPL v3 正文保存在 [licenses/GPL-3.0.txt](licenses/GPL-3.0.txt)。其余未另行声明许可的自研源码遵循仓库根目录的 [MIT 许可证](../LICENSE)；第三方适配目录与带 `.NOTICE.md` 的文件保留各自上游许可与来源声明。

旧运行文件头引用的原始 `LICENSE`、`NOTICE.md`、`patches/bridge.cs.txt` 未找到。现已补写[本地修改声明](third-party/raidable-bases/NOTICE.md)并修正源码头部引用；当前完整修改版可防止桥接代码丢失，但仍没有原始补丁、上游原始文件哈希或可重放的补丁生成流程。

第三方修改的上游参考页：[Raidable Bases](https://umod.org/plugins/raidable-bases)。该地址由插件项目名称对应记录，不声称本轮已验证本地修改版的具体下载版本或上游提交。以后补齐来源时记录确切提交/版本和修改记录。

## 日常基础适配

- [Farm Tools](third-party/farm-tools/NOTICE.md)：MIT 上游，增加本服主人/队友及建造权限检查、手持种苗限制。
- [Extended Recycler](third-party/extended-recycler/NOTICE.md)：MIT 上游，按服主要求增加队友回收开关。

两者均已按安装记录部署，源码与运行端有哈希核对；不表示多人游戏行为已全部实测。

## 种植联动

[PlantLink.cs](plugins/PlantLink.cs) 沿已归档的 `PlantAura.cs` 演进；复用 Farm Tools 的 MIT 种植插槽逻辑，来源和许可证保存在 [PlantLink.NOTICE.md](plugins/PlantLink.NOTICE.md)。`/plink` 提供同层播种、成熟收获/枯株清理及取克隆，`/paura` 保留附近光环；规则见 [装备与生产成长](../docs/systems/progression.md)。

## 移动遭遇活动

`plugins/ConvoyEvent.cs` 与 `plugins/ArmoredTrainEvent.cs` 为本服独立实现的道路车队和地表列车。玩法参考 Adem 的商业插件公开介绍；未使用其商业源码或付费素材。地图标记参考本服抄家活动使用的原生 API，具体代码复用情况见各插件的 `.NOTICE.md`。

四档装甲车队（[ConvoyEvent.cs](plugins/ConvoyEvent.cs)）与装甲列车（[ArmoredTrainEvent.cs](plugins/ArmoredTrainEvent.cs)）已将战斗与奖励逻辑合入主插件并复用 [EventCore.cs](plugins/EventCore.cs)；细则与编组见 [世界与公共活动](../docs/systems/world-events.md)。

## 吃枣药丸/化学极乐

[ZaoPills.cs](plugins/ZaoPills.cs) 为本服独立开发的单文件制药插件（v2.0.0），涵盖材料采集、猫爪活体采心、调制台“化学极乐”UI、药效面板、个人白天、502 胶水、蒙汗药、华子、自杀重生药以及箱子/Boss 神经催化剂掉落，使用统一轻量 Carbon JSON 持久化（`ZaoPills/State.json`）。配表与生成方式见 [配置示例](../config-templates/zao-pills/README.md)，规则以 [吃枣药丸文档](../docs/systems/zao-pills.md) 为准。

## 通用自定义物品图标

[ServerItemIcons.cs](plugins/ServerItemIcons.cs) 为本服独立实现的显示组件，复用已安装 ImageLibrary 的本地图片导入与缓存。2026-10-03 首版覆盖武直烟、坦克烟、油井卡各四档，共 12 张；按原生物品 shortname 与既有 skin 精确绑定，仅修改图标字段，不改变数量、皮肤身份、权限、消耗、奖励或原生堆叠判断。属于显示便利改进，不新增成长收益。吃枣药丸继续自行管理其 30 张图标。

绑定表见 [配置模板](../config-templates/server-item-icons/ServerItemIcons.json)，导出图及哈希见 [素材清单](../config-templates/server-item-icons/icons.manifest.json)，统一美术约定及完整生成提示保存在 [风格记录](../docs/assets/server-item-icons/style-and-prompts-v1.json)。素材采用简化军用物品轮廓、绿/蓝/紫/金四档、大号 1–4 标记及透明背景；[64 像素预览](../docs/assets/server-item-icons/preview-64-v1.png) 用于后续扩展对照。`python3 tools/prepare-server-item-icons.py` 校验透明度、尺寸、边距、唯一身份并生成预览，不部署；`--inputs` 接受本地生成原图清单进行裁切与缩放。

部署配置至 `carbon/configs/ServerItemIcons.json`，图片至 `carbon/data/ServerItemIcons/icons/`，最后放入插件。加载后刷新已有库存/储物/掉落物，后续物品进入容器时应用图标；堆叠前同步同身份物品的新旧图标 CRC，保留原生堆叠结果。管理员 `servericons.status` 查看注册和在线背包匹配数量，`servericons.reload` 仅重读图片；修改绑定表须重载本显示插件。可供其他自研菜单调用 `GetIcon(shortname, skin)` 获取图片 CRC；GUIShop 等现有商品菜单尚未接入该接口，不属于本轮已验证范围。

首版已通过本机 DLL 编译、24 项字段隔离/身份映射/旧新图标同步等替身检查和 12 张素材校验，已部署并确认服务端注册 12/12。本轮未重载挑战插件，部署前后四个玩法插件及其配置哈希一致；没有发放测试物品。检查时在线玩家背包没有这 12 类物品，因此背包实机显示与原生堆叠仍待游戏内验收，不能以注册成功代替。后续图标导入失败保留上次成功映射。需撤回时先卸载本组件并保留 ImageLibrary 缓存；已写入物品的图标不会因卸载立即消失，若要恢复原生图标需另行针对这 12 个身份清理图标字段，不能清空全服图片缓存。

## 流星雨巨矿原型

[MeteorShower.cs](plugins/MeteorShower.cs) 为本服正式版流星雨插件（缩放桥接 MIT 局部复用见 [MeteorShower.NOTICE.md](plugins/MeteorShower.NOTICE.md)），玩法规则见 [世界与公共活动](../docs/systems/world-events.md)，配置模板见 [模板说明](../config-templates/meteor-shower/README.md)。


## 流星雨完整首版

[MeteorShower.cs](plugins/MeteorShower.cs) 1.0.0 沿用上面的已部分实机验收单矿后端，接入 7～10 颗预告、安全选点、巨大矿体斜向坠落、90～120 分钟随机刷新、逐枚 C4 耐久返还票据及独立奖励箱期限。正式配置启用有限库存和正式奖励，睡前自动刷新关闭；完整波次仍待次日游戏内验收。原型及查看工具运行端卸载并归档，历史源码与审计保留；旧管理员命令迁移为 `meteor.node.*`，整波用 `meteor.start`、`meteor.status`、`meteor.auto` 和 `meteor.stop`。

配置与命令见 [模板说明](../config-templates/meteor-shower/README.md)，本服后端复用和 MIT 缩放桥接许可见 [来源声明](plugins/MeteorShower.NOTICE.md)。

## 本服共用底层辅助（历史遗留）

`shared/RecordJournal.cs`、`shared/MapIdentity.cs`、`shared/RewardFrameBudget.cs` 与 `shared/AccountSnapshot.cs` 为历史共用组件；现网已重写的活动、QoL 与 `ZaoPills v2.0.0` 均已改用标准 Carbon JSON 持久化并移除此类样板，仅保留供尚未整合的历史原型按需参考。
