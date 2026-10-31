# 插件源码与来源

2026-09-23：LocalLab 已从运行目录移除，`plugins/LocalLab.cs` 仅为历史源码。修改后的 Server Info 源码见 [server-info](third-party/server-info/NOTICE.md)。

## 公共设施自动维护

[PublicUtilities.cs](plugins/PublicUtilities.cs) 0.1.0 为本服独立实现，使用原生模拟保险丝和水箱压力接口维持公共供电、供水，不生成维护物品。已确认全功能范围，离线行为检查与本机 API 编译通过，2026-10-09 按服主要求部署启用，服务端最高电网阶段与满压供水已核实，普通玩家使用待验；见[专项记录](../docs/design/43-public-utilities.md)、[配置示例](../config-templates/public-utilities/README.md)及[部署记录](../docs/public-utilities-deployment-2026-10-09.md)。

## 初始源码快照

- `plugins/LocalLab.cs`：本地 Carbon 热加载验证插件，原文件作者字段为 Codex。
- `plugins/KittyRaidExtensions.cs`：本服突袭购买、难度池、私有区域扩展；原文件声明 GPL-3.0-or-later，保留原样。
- `third-party/raidable-bases/RaidableBases.cs`：运行目录中已经修改的 RaidableBases，现带 Kitty bridge v6 接口。它不是原版上游文件；单独保留，避免只保存扩展而丢掉所依赖的桥接实现。

快照的来源路径、版本和 SHA-256 见 [本地清单](../manifests/plugins.local.json)。这里记录文件来源，不代表本轮重新编译或实测。

KittyRaidExtensions 依赖 RaidableBases 的 `KittyApiVersion`、`KittySpawn` 等接口以及 Economics；普通上游 RaidableBases 不能假定直接替代这份适配版。

## 许可与待补材料

这两份突袭相关源码原本就有 GPL-3.0-or-later 声明；本轮不改许可证。GNU GPL v3 正文保存在 [licenses/GPL-3.0.txt](licenses/GPL-3.0.txt)。其余自研内容暂不额外授予公开许可。

旧运行文件头引用的原始 `LICENSE`、`NOTICE.md`、`patches/bridge.cs.txt` 未找到。现已补写[本地修改声明](third-party/raidable-bases/NOTICE.md)并修正源码头部引用；当前完整修改版可防止桥接代码丢失，但仍没有原始补丁、上游原始文件哈希或可重放的补丁生成流程。

第三方修改的上游参考页：[Raidable Bases](https://umod.org/plugins/raidable-bases)。该地址由插件项目名称对应记录，不声称本轮已验证本地修改版的具体下载版本或上游提交。以后补齐来源时记录确切提交/版本和修改记录。

## 日常基础适配

- [Farm Tools](third-party/farm-tools/NOTICE.md)：MIT 上游，增加本服主人/队友及建造权限检查、手持种苗限制。
- [Extended Recycler](third-party/extended-recycler/NOTICE.md)：MIT 上游，按服主要求增加队友回收开关。

两者均已按安装记录部署，源码与运行端有哈希核对；不表示多人游戏行为已全部实测。

## 种植联动

[PlantLink.cs](plugins/PlantLink.cs) 0.2.6 沿 [PlantAura.cs](plugins/PlantAura.cs) 0.1.2 演进；复用 Farm Tools 的 MIT 种植插槽逻辑，来源和许可证保存在 [PlantLink.NOTICE.md](plugins/PlantLink.NOTICE.md)。`/plink` 提供同层播种、成熟收获/枯株清理及取克隆，`/paura` 保留附近光环。两份源码用于演进与回退，运行时只能加载其中一份，不能同时注册旧命令。首版离线技术验证通过，2026-10-08 已按服主要求部署并更新 `/info`，游戏内验收待反馈；迁移、故障边界和待验项目见[开发记录](../docs/plant-link-development-2026-10-08.md)。

## 移动遭遇活动

`plugins/ConvoyEvent.cs` 与 `plugins/ArmoredTrainEvent.cs` 为本服独立实现的道路车队和地表列车。玩法参考 Adem 的商业插件公开介绍；未使用其商业源码或付费素材。地图标记参考本服抄家活动使用的原生 API，具体代码复用情况见各插件的 `.NOTICE.md`。

四档扩展使用共用 `plugins/MobileEventCombat.cs` 处理本场坦克、武直、火焰和分段掉落，使用 `plugins/MobileEventRewards.cs` 按场次结算油井卡/武直烟，复用OilRigCards及HeliChallenge的既有物品身份。源码、配置示例及验证状态以[集成记录](../docs/mobile-events-development-2026-09-26.md)为准；四档已按服主后续要求于22:48部署加载，22:54已按服主授权开启四档自动刷新，尚未通过四档实机验收。

两项分别调度，可同时存在；细则见[已确认策划](../docs/design/32-armored-train-and-convoy.md)，交叉验证与游戏内验收边界见[集成记录](../docs/mobile-events-development-2026-09-26.md)。首版源码离线编译及规则验证已完成，已按服主要求部署进行实机排障，后续已按服主要求开启四档自动刷新；这不等于真实移动、甲板与战斗行为已验收。当前结果见[部署记录](../docs/mobile-events-deployment-2026-09-26.md)。

## 吃枣药丸/化学极乐

[ZaoPills.cs](plugins/ZaoPills.cs) 为本服独立开发的制药插件。源码分块维护在 [zao-pills](zao-pills/)，由 `python3 tools/build-zao-pills.py` 拼装为单个 Carbon/Oxide 插件；不得直接编辑运行目录作为草稿。配表与生成方式见[配置示例](../config-templates/zao-pills/README.md)，规则以[最新策划](../docs/design/35-zao-pills-design.md)为准。当前首版源码及离线技术检查已完成，2026-10-03 按服主授权部署 0.1.6，30 张物品图标和三个自研菜单已接入，夜视滤镜、普通调制台配方原料接收、矿点粉末及奖励自动合堆已更新；游戏内完整玩法验收仍待进行，图标边缘正在按服主反馈修订。配置模板默认关闭，运行来源启用范围及管理员正式物品发放命令见最新策划；卡房范围机制已按服主要求移除。

重生原药的热重载交接与 0.5.12 正常关停封存见[性能审计](../docs/plugin-performance-audit-2026-10-21.md)。`zao-pills/ZaoPills.RespawnShutdown.cs` 为本服独立实现；只有原生存档、档身份、账本和原 UID 证明齐全才冷恢复原药，其他载荷保留核对。它不覆盖进程被强杀或未完成封存，也不作为通用物品生成器。

## 通用自定义物品图标

[ServerItemIcons.cs](plugins/ServerItemIcons.cs) 为本服独立实现的显示组件，复用已安装 ImageLibrary 的本地图片导入与缓存。2026-10-03 首版覆盖武直烟、坦克烟、油井卡各四档，共 12 张；按原生物品 shortname 与既有 skin 精确绑定，仅修改图标字段，不改变数量、皮肤身份、权限、消耗、奖励或原生堆叠判断。属于显示便利改进，不新增成长收益。吃枣药丸继续自行管理其 30 张图标。

绑定表见[配置模板](../config-templates/server-item-icons/ServerItemIcons.json)，导出图及哈希见[素材清单](../config-templates/server-item-icons/icons.manifest.json)，统一美术约定及完整生成提示保存在[风格记录](../docs/design/assets/server-item-icons/style-and-prompts-v1.json)。素材为本轮独立生成，采用简化军用物品轮廓、绿/蓝/紫/金四档、大号 1–4 标记及透明背景；[64 像素预览](../docs/design/assets/server-item-icons/preview-64-v1.png)用于后续扩展对照。`python3 tools/prepare-server-item-icons.py` 校验透明度、尺寸、边距、唯一身份并生成预览，不部署；`--inputs` 接受本地生成原图清单进行裁切与缩放。

部署配置至 `carbon/configs/ServerItemIcons.json`，图片至 `carbon/data/ServerItemIcons/icons/`，最后放入插件。加载后刷新已有库存/储物/掉落物，后续物品进入容器时应用图标；堆叠前同步同身份物品的新旧图标 CRC，保留原生堆叠结果。管理员 `servericons.status` 查看注册和在线背包匹配数量，`servericons.reload` 仅重读图片；修改绑定表须重载本显示插件。可供其他自研菜单调用 `GetIcon(shortname, skin)` 获取图片 CRC；GUIShop 等现有商品菜单尚未接入该接口，不属于本轮已验证范围。

首版已通过本机 DLL 编译、24 项字段隔离/身份映射/旧新图标同步等替身检查和 12 张素材校验，已部署并确认服务端注册 12/12。本轮未重载挑战插件，部署前后四个玩法插件及其配置哈希一致；没有发放测试物品。检查时在线玩家背包没有这 12 类物品，因此背包实机显示与原生堆叠仍待游戏内验收，不能以注册成功代替。后续图标导入失败保留上次成功映射。需撤回时先卸载本组件并保留 ImageLibrary 缓存；已写入物品的图标不会因卸载立即消失，若要恢复原生图标需另行针对这 12 个身份清理图标字段，不能清空全服图片缓存。

## 流星雨巨矿原型

[MeteorShowerPrototype.cs](plugins/MeteorShowerPrototype.cs) 为默认关闭的受控测试原型，使用四类原生矿体和 10/20/30 米尺寸。0.2.2 包含按剩余矿量切换的原生磨损阶段、待爆 C4 表面迁移及采尽时原生闪光/音效，另包含单矿有限库存、按工具间隔计算的镐采、C4 预留与逐枚结算、公开溢出掉落、单次奖励箱及发奖审计；不自动刷新。当前源码通过本机 DLL 编译和 338 项替身行为检查，已从有限库存模拟切换为服主授权的手动真实结算，逐项验收中；30 米大档视觉已获确认，10 米小档命中、矿量提示与逐阶段缩小已确认，小档 C4 与超额返还获反馈，中/大档资源及箱子状态已在服务端验证；满包掉落、精英箱和立即可开密码箱已获服主实机确认，工具时长、多人及中断恢复仍待验，整波未实现。缩放桥接的 MIT 局部复用及本服箱子 API 复用见[来源声明](plugins/MeteorShowerPrototype.NOTICE.md)，命令、故障限制及待验步骤见[开发记录](../docs/meteor-shower-prototype-development-2026-10-03.md)。正式玩法以[专项策划](../docs/design/41-meteor-shower-event.md)为准。


## 流星雨完整首版

[MeteorShower.cs](plugins/MeteorShower.cs) 1.0.0 沿用上面的已部分实机验收单矿后端，接入 7～10 颗预告、安全选点、巨大矿体斜向坠落、90～120 分钟随机刷新、逐枚 C4 耐久返还票据及独立奖励箱期限。正式配置启用有限库存和正式奖励，睡前自动刷新关闭；完整波次仍待次日游戏内验收。原型及查看工具运行端卸载并归档，历史源码与审计保留；旧管理员命令迁移为 `meteor.node.*`，整波用 `meteor.start`、`meteor.status`、`meteor.auto` 和 `meteor.stop`。

实现、恢复边界、技术验证与待验清单见[交付记录](../docs/meteor-shower-development-2026-10-03.md)，配置与故障核对命令见[模板说明](../config-templates/meteor-shower/README.md)，本服后端复用和 MIT 缩放桥接许可见[来源声明](plugins/MeteorShower.NOTICE.md)。

## 本服共用增量日志

`shared/RecordJournal.cs` 是本服独立实现的纯数据日志，不单独作为插件加载。`python3 tools/sync-record-journal.py` 将其嵌入坦克、油井、移动活动、称号、菜单、交易及药丸等消费方，完整路径以该脚本的 TARGETS 为准；药丸再执行 `python3 tools/build-zao-pills.py`。修改共用实现后须同时生成并审阅所有使用方，仓库检查会核对生成结果。文件格式、迁移、恢复、回滚及逐插件性能状态见[性能审计](../docs/plugin-performance-audit-2026-10-21.md)。

`shared/RewardFrameBudget.cs` 通过主线程 AppDomain 中的整数数组让坦克奖励、科学家生成/初始化、油井退卡/派波、车队与列车部署/清理、移动战斗清理、回收缺失回执、武直/猜数字/每日奖励与每日被动进度写入等重活共享帧槽，跨插件重载保留同一帧占用，不持有旧插件或游戏对象。修改后执行 `python3 tools/sync-reward-frame-budget.py`；它限制相关工作每帧处理量，不能限制 Rust 原生死亡流程或单次磁盘同步的耗时。

`shared/AccountSnapshot.cs` 统一本服对标准 Economics 余额文件的同步/流式核查。`python3 tools/sync-account-snapshot.py` 将其嵌入 DailyRewards 和 KittyRaidExtensions；它不修改账户值，也不替代提供方的保存 API。余额仍由 Economics 管理，完整文件的读取/保存成本须单独测量。

`shared/MapIdentity.cs` 提供本服完整档身份、启动时原生时间精度比较及持久隔离。`python3 tools/sync-map-identity.py` 将其生成到车队、移动战斗、坦克归属、突袭、大铁球及药丸私有分块；药丸随后重新拼装。启动归一须先保存，运行中的工作计划仍核精确世界字段。非空旧弱账不自动补 WipeId，已确认空窗的状态须先持久归档，详细边界见[性能审计](../docs/plugin-performance-audit-2026-10-21.md)。

## Carbon 锁箱钩子维护

[CarbonCrateHackFix.cs](plugins/CarbonCrateHackFix.cs) 为本服独立实现的维护组件，针对已核对的 Carbon `CanHackCrate` 注入位置与当前原生方法栈不匹配，恢复油井激活和大铁球认领所需入口。没有复制第三方源码，不改奖池、权限或生成实体；仅接受已验证的方法/模块指纹，未知版本拒绝安装。版本、技术验证及实际部署状态见[性能审计批次六十五](../docs/plugin-performance-audit-2026-10-21.md#批次六十五carbon-锁箱钩子兼容修复2026-10-22)。

管理员/服务器命令 `cratehackfix.status` 查看指纹、补丁数量与恢复结果，`cratehackfix.native` 输出方法诊断，`cratehackfix.retry` 在闸门通过后重试。平台仍含坏钩子时，卸载保留进程内唯一静态补丁，防止立即重新生成非法 IL；不持有插件实例、计时器或游戏对象，相同源码热重载接管同一补丁。平台已修正并确认不再需要时才撤除，不能将普通卸载当作撤回该进程修复。进程重启后须重新加载组件；更换平台版本须重新核对指纹。2026-10-23 的框架更新与 0.1.4 重新核验见[审计批次七十](../docs/plugin-performance-audit-2026-10-21.md#批次七十框架更新后的锁箱兼容重新核验2026-10-23)。
