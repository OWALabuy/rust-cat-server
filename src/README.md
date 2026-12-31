# 插件源码与来源

本目录存放本服自研插件（`plugins/`）与含本地适配的第三方插件（`third-party/`）。旧 `ServerInfo` 已下线，由自研 Gruvbox 资讯栏与百科插件 [CatBulletin.cs](plugins/CatBulletin.cs) 接管 `/info`、`/news`、`/guide` 与进服欢迎私聊。

## 公共设施自动维护

[PublicUtilities.cs](plugins/PublicUtilities.cs) 0.1.0 为本服独立实现，使用原生模拟保险丝和水箱压力接口维持公共供电、供水，不生成维护物品；功能与配置示例见 [日常活动与 QoL](../docs/systems/daily-and-qol.md) 及 [配置示例](../config-templates/public-utilities/README.md)。

## 突袭基地与购买扩展

- `plugins/KittyRaidExtensions.cs`：本服突袭购买、难度池、私有区域扩展；原文件声明 GPL-3.0-or-later，保留原样。
- `third-party/raidable-bases/RaidableBases.cs`：带 Kitty bridge v6 接口的本地适配版 RaidableBases，单独纳入版本控制以保证与 `KittyRaidExtensions` 的桥接契约一致。

初始快照记录见 [本地清单](../manifests/plugins.local.json)。`KittyRaidExtensions` 依赖 `RaidableBases` 的 `KittyApiVersion`、`KittySpawn` 等接口以及 `Economics`。

## 许可说明

上述两份突袭相关源码遵循 GPL-3.0-or-later，许可证正文保存在 [licenses/GPL-3.0.txt](licenses/GPL-3.0.txt)。其余未另行声明许可的自研源码遵循仓库根目录的 [MIT 许可证](../LICENSE)；第三方适配目录与带 `.NOTICE.md` 的文件保留各自上游许可与来源声明（详见 [RaidableBases 本地修改声明](third-party/raidable-bases/NOTICE.md)，上游项目页：[Raidable Bases](https://umod.org/plugins/raidable-bases)）。

## 日常基础适配

- [Extended Recycler](third-party/extended-recycler/NOTICE.md)：MIT 上游，增加队友回收开关、组件热重载清理与三态存档写锁保护（旧 `FarmTools` 已随 [PlantLink.cs](plugins/PlantLink.cs) 上线退役移除，历史致谢保留于 [PlantLink.NOTICE.md](plugins/PlantLink.NOTICE.md)）。
- [GUI Shop](third-party/gui-shop/NOTICE.md)：猫币商店主库，含跨插件自定义商品桥接、官方本地化商品名回退与防错退款保护。
- [Infinite Vending Stock](third-party/infinite-vending-stock/NOTICE.md) 与 [Backpacks](third-party/backpacks/NOTICE.md)：NPC 基础售货机补货边界控制与三语背包掉落名适配。

## 种植联动

[PlantLink.cs](plugins/PlantLink.cs)（v2.0.0）采用纯原生 Carbon/Oxide 钩子（零 Harmony 补丁）重写，提供常驻开关的同栋同层种植、同品种收获/清枯与同基因克隆（`/plink`，旧 `/paura` 已下线并保留迁移提示）；历史来源记录保存在 [PlantLink.NOTICE.md](plugins/PlantLink.NOTICE.md)，规则见 [装备与生产成长](../docs/systems/progression.md)。

## 移动遭遇活动

`plugins/ConvoyEvent.cs` 与 `plugins/ArmoredTrainEvent.cs` 为本服独立实现的道路车队和地表列车。玩法参考 Adem 的商业插件公开介绍；未使用其商业源码或付费素材。地图标记参考本服抄家活动使用的原生 API，具体代码复用情况见各插件的 `.NOTICE.md`。

四档装甲车队（[ConvoyEvent.cs](plugins/ConvoyEvent.cs)）与装甲列车（[ArmoredTrainEvent.cs](plugins/ArmoredTrainEvent.cs)）已将战斗与奖励逻辑合入主插件并复用 [EventCore.cs](plugins/EventCore.cs)；细则与编组见 [世界与公共活动](../docs/systems/world-events.md)。

## 吃枣药丸/化学极乐

[ZaoPills.cs](plugins/ZaoPills.cs) 为本服独立开发的单文件制药插件（v2.0.0），涵盖材料采集、猫爪活体采心、调制台“化学极乐”UI、药效面板、个人白天、502 胶水、蒙汗药、华子、自杀重生药以及箱子/Boss 神经催化剂掉落，使用统一轻量 Carbon JSON 持久化（`ZaoPills/State.json`）。配表与生成方式见 [配置示例](../config-templates/zao-pills/README.md)，规则以 [吃枣药丸文档](../docs/systems/zao-pills.md) 为准。

## 通用自定义物品图标

[ServerItemIcons.cs](plugins/ServerItemIcons.cs) 为本服独立实现的显示组件，复用已安装 ImageLibrary 的本地图片导入与缓存。2026-10-03 首版覆盖武直烟、坦克烟、油井卡各四档，共 12 张；按原生物品 shortname 与既有 skin 精确绑定，仅修改图标字段，不改变数量、皮肤身份、权限、消耗、奖励或原生堆叠判断。属于显示便利改进，不新增成长收益。吃枣药丸继续自行管理其 30 张图标。

绑定表见 [配置模板](../config-templates/server-item-icons/ServerItemIcons.json)，导出图及哈希见 [素材清单](../config-templates/server-item-icons/icons.manifest.json)，统一美术约定及完整生成提示保存在 [风格记录](../docs/assets/server-item-icons/style-and-prompts-v1.json)。素材采用简化军用物品轮廓、绿/蓝/紫/金四档、大号 1–4 标记及透明背景；[64 像素预览](../docs/assets/server-item-icons/preview-64-v1.png) 用于后续扩展对照。`python3 tools/prepare-server-item-icons.py` 校验透明度、尺寸、边距、唯一身份并生成预览，不部署；`--inputs` 接受本地生成原图清单进行裁切与缩放。

部署配置至 `carbon/configs/ServerItemIcons.json`，图片至 `carbon/data/ServerItemIcons/icons/`，最后放入插件。加载后刷新已有库存/储物/掉落物，后续物品进入容器时应用图标；堆叠前同步同身份物品的新旧图标 CRC，保留原生堆叠结果。管理员 `servericons.status` 查看注册和在线背包匹配数量，`servericons.reload` 仅重读图片；修改绑定表须重载本显示插件。可供其他自研菜单调用 `GetIcon(shortname, skin)` 获取图片 CRC。

## 流星雨巨矿活动

[MeteorShower.cs](plugins/MeteorShower.cs) 1.0.0 为本服正式版流星雨插件（缩放桥接 MIT 局部复用见 [MeteorShower.NOTICE.md](plugins/MeteorShower.NOTICE.md)），涵盖 7–10 颗预告、安全选点、巨大矿体斜向坠落、90–120 分钟随机刷新、逐枚 C4 耐久返还票据及独立奖励箱期限。玩法规则见 [世界与公共活动](../docs/systems/world-events.md)，配置与命令见 [模板说明](../config-templates/meteor-shower/README.md)。
