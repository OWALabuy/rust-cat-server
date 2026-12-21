# Extended Recycler 本服适配

上游 The Friendly Chap / Orange，1.2.8，MIT（完整声明保留于源码）。官方来源 https://umod.org/plugins/extended-recycler ，下载 https://umod.org/plugins/ExtendedRecycler.cs 。原下载 SHA-256：`fd47cfb4d881dd0d69afaf3489976270aa3c6d2fe345eaf8fc587618ff613c65`。

2026-09-22 根据服主要求增加 `4. Allow owner teammates to pickup` 配置：在仅主人回收规则上允许回收者所在原生队伍包含放置者；默认 false，本服显式 true。保留建造权限检查，不授权陌生人。不改变制作额度、物品掉落或分解收益。上游版本标签保留，以哈希区分本地代码。

2026-10-09 商店接入：增加 `CreateShopItem` 与 `IsShopItem` API，仅生成待交易物品和核验专用短名/皮肤/规范名称（兼容旧英文名称）。API不发放给玩家，不消耗制作额度；关闭制作使用原有配置开关。原有个人机器、原生队友锤击回收和分解收益规则保留。新增仅管理员/服务器可用的 `recycler.status`，只读核查当前制作与收回开关。

本服语言适配将俄语与中文地区码归一。默认文案在 `LoadDefaultMessages` 注册，英文与模板同步。提示区分仅限本人和允许队友两种回收设置。制作材料和无限额度按请求玩家语言提示。语言包见 [ru/ExtendedRecycler.json](../../../config-templates/pve-essentials/lang/ru/ExtendedRecycler.json)。物品识别继续使用原规范名称。
