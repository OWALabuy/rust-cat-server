# 插件源码与来源

2026-09-23：LocalLab 已从运行目录移除，`plugins/LocalLab.cs` 仅为历史源码。修改后的 Server Info 源码见 [server-info](third-party/server-info/NOTICE.md)。

## 初始源码快照

- `plugins/LocalLab.cs`：本地 Carbon 热加载验证插件，原文件作者字段为 Codex。
- `plugins/KittyRaidExtensions.cs`：本服突袭购买、难度池、私有区域扩展；原文件声明 GPL-3.0-or-later，保留原样。
- `third-party/raidable-bases/RaidableBases.cs`：运行目录中已经修改的 RaidableBases，现带 Kitty bridge v6 接口。它不是原版上游文件；单独保留，避免只保存扩展而丢掉所依赖的桥接实现。

快照的来源路径、版本和 SHA-256 见 [本地清单](../manifests/plugins.local.json)。这里记录文件来源，不代表本轮重新编译或实测。

KittyRaidExtensions 依赖 RaidableBases 的 `KittyApiVersion`、`KittySpawn` 等接口以及 Economics；普通上游 RaidableBases 不能假定直接替代这份适配版。

## 许可与待补材料

这两份突袭相关源码原本就有 GPL-3.0-or-later 声明；本轮不改许可证。GNU GPL v3 正文保存在 [licenses/GPL-3.0.txt](licenses/GPL-3.0.txt)。其余自研内容暂不额外授予公开许可。

旧运行文件头引用的原始 `LICENSE`、`NOTICE.md`、`patches/bridge.cs.txt` 未找到。现已补写[本地修改声明](third-party/raidable-bases/NOTICE.md)并修正源码头部引用；当前完整修改版可防止桥接代码丢失，但仍没有原始补丁、上游原始文件哈希或可重放的补丁生成流程。

第三方修改的上游参考页：[Raidable Bases](https://umod.org/plugins/raidable-bases)。该地址由插件项目名称对应记录，不声称本轮已验证本地修改版的具体下载版本或上游提交。以后补齐来源时记录确切提交／版本和修改记录。

## 日常基础适配

- [Farm Tools](third-party/farm-tools/NOTICE.md)：MIT 上游，增加本服主人／队友及建造权限检查、手持种苗限制。
- [Extended Recycler](third-party/extended-recycler/NOTICE.md)：MIT 上游，按服主要求增加队友回收开关。

两者均已按安装记录部署，源码与运行端有哈希核对；不表示多人游戏行为已全部实测。

## 移动遭遇活动

`plugins/ConvoyEvent.cs` 与 `plugins/ArmoredTrainEvent.cs` 为本服独立实现的道路车队和地表列车。玩法参考 Adem 的商业插件公开介绍；未使用其商业源码或付费素材。地图标记参考本服抄家活动使用的原生 API，具体代码复用情况见各插件的 `.NOTICE.md`。

四档扩展使用共用 `plugins/MobileEventCombat.cs` 处理本场坦克、武直、火焰和分段掉落，使用 `plugins/MobileEventRewards.cs` 按场次结算油井卡／武直烟，复用OilRigCards及HeliChallenge的既有物品身份。源码、配置示例及验证状态以[集成记录](../docs/mobile-events-development-2026-09-26.md)为准；四档已按服主后续要求于22:48部署加载，22:54已按服主授权开启四档自动刷新，尚未通过四档实机验收。

两项分别调度，可同时存在；细则见[已确认策划](../docs/design/32-armored-train-and-convoy.md)，交叉验证与游戏内验收边界见[集成记录](../docs/mobile-events-development-2026-09-26.md)。首版源码离线编译及规则验证已完成，已按服主要求部署进行实机排障，后续已按服主要求开启四档自动刷新；这不等于真实移动、甲板与战斗行为已验收。当前结果见[部署记录](../docs/mobile-events-deployment-2026-09-26.md)。

## 吃枣药丸／化学极乐

[ZaoPills.cs](plugins/ZaoPills.cs) 为本服独立开发的制药插件。源码分块维护在 [zao-pills](zao-pills/)，由 `python3 tools/build-zao-pills.py` 拼装为单个 Carbon／Oxide 插件；不得直接编辑运行目录作为草稿。配表与生成方式见[配置示例](../config-templates/zao-pills/README.md)，规则以[最新策划](../docs/design/35-zao-pills-design.md)为准。当前首版源码及离线技术检查已完成，2026-10-03 按服主授权部署 0.1.6，30 张物品图标和三个自研菜单已接入，夜视滤镜、普通调制台配方原料接收、矿点粉末及奖励自动合堆已更新；游戏内完整玩法验收仍待进行，图标边缘正在按服主反馈修订。配置模板默认关闭，运行来源启用范围、卡房边界及管理员正式物品发放命令见最新策划。

## 流星雨巨矿原型

[MeteorShowerPrototype.cs](plugins/MeteorShowerPrototype.cs) 为默认关闭的受控测试原型，使用四类原生矿体和 10／20／30 米尺寸。0.2.2 包含按剩余矿量切换的原生磨损阶段、待爆 C4 表面迁移及采尽时原生闪光／音效，另包含单矿有限库存、按工具间隔计算的镐采、C4 预留与逐枚结算、公开溢出掉落、单次奖励箱及发奖审计；不自动刷新。当前源码通过本机 DLL 编译和 338 项替身行为检查，已从有限库存模拟切换为服主授权的手动真实结算，逐项验收中；30 米大档视觉已获确认，10 米小档命中、矿量提示与逐阶段缩小已确认，小档 C4 与超额返还获反馈，中／大档资源及箱子状态已在服务端验证；满包掉落、精英箱和立即可开密码箱已获服主实机确认，工具时长、多人及中断恢复仍待验，整波未实现。缩放桥接的 MIT 局部复用及本服箱子 API 复用见[来源声明](plugins/MeteorShowerPrototype.NOTICE.md)，命令、故障限制及待验步骤见[开发记录](../docs/meteor-shower-prototype-development-2026-10-03.md)。正式玩法以[专项策划](../docs/design/41-meteor-shower-event.md)为准。


## 流星雨完整首版

[MeteorShower.cs](plugins/MeteorShower.cs) 1.0.0 沿用上面的已部分实机验收单矿后端，接入 7～10 颗预告、安全选点、巨大矿体斜向坠落、90～120 分钟随机刷新、逐枚 C4 耐久返还票据及独立奖励箱期限。正式配置启用有限库存和正式奖励，睡前自动刷新关闭；完整波次仍待次日游戏内验收。原型及查看工具运行端卸载并归档，历史源码与审计保留；旧管理员命令迁移为 `meteor.node.*`，整波用 `meteor.start`、`meteor.status`、`meteor.auto` 和 `meteor.stop`。

实现、恢复边界、技术验证与待验清单见[交付记录](../docs/meteor-shower-development-2026-10-03.md)，配置与故障核对命令见[模板说明](../config-templates/meteor-shower/README.md)，本服后端复用和 MIT 缩放桥接许可见[来源声明](plugins/MeteorShower.NOTICE.md)。
