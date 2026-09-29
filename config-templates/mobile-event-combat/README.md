# 移动活动共用战斗组件配置示例

`MobileEventCombat.json`仅为源码配套示例，不是运行配置。默认`Enabled=false`，火区最长12秒，护航高度55米；后两项为可调工程初值，未代表射界或强度已通过实机验收。

该组件供ConvoyEvent和ArmoredTrainEvent共用，自己不定时生成活动。需要现有TruePVE、PreventLooting、BetterLoot及已加载的活动源码；稀有奖励另由MobileEventRewards调用已启用的OilRigCards和HeliChallenge处理。MobileEventRewards不单独配置奖池或开启野外来源，概率按已确认四档方案固定。

隔离验收时先加载基础保护、既有奖励物品插件和更新后的HeliChallenge，再加载MobileEventCombat、MobileEventRewards及两活动；核实各组件ready后，显式启用此战斗组件。两活动的自动刷新继续关闭，先分别使用四档管理命令验收。列车还需逐档校准甲板坐标及设置ValidatedTiers，不能直接把示例坐标视作已验证布局。

来源、变更与检查范围见[集成记录](../../docs/mobile-events-development-2026-09-26.md)。配置示例没有复制到服务器运行目录；不要用测试掉落补入正式经济。
