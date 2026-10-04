# 皮肤回收与空投商品扩充（2026-10-03）

状态：服主要求已实现并部署；新增价格为可调整试价，尚未完成实际交易与收益验收。承接[经济部署记录](economy-v2-deployment-2026-09-30.md)。

玩家问题：普通AK等枪械带皮肤无法回收，商店“全部出售”也漏算皮肤枪；M16、地雷与部分空投物品没有回收出口。本轮扩展成长经济目录并修复批量出售的减负功能，沿用原价格、耐久折价、主背包清包范围、预览确认和中断账本，不增加免费物品或付款。

## 身份与皮肤规则

普通商品配置 `AllowCosmeticSkins=true` 后，不论外观皮肤ID，均使用同一基础商品报价。目录快照中的 `any_skin` 映射到此开关；本轮对99项普通武器、枪配和装备设施启用，医疗、普通卡与专用油井卡不启用。非零商品皮肤仍必须精确相等，即使误开此选项也不能混卖档位。

服主特别确认油井卡、武直烟、坦克烟不能取消皮肤校验。四档油井卡保持短名、档位皮肤、专用名称和OilRigCards身份核验；武直/坦克8档烟继续由原GUIShop路径精确匹配，购买/回收价格和权限不变。特殊名称、蓝图与实例数据仍受保护。

不再依赖已生成的HeldEntity判断皮肤是否属于普通枪，因此放在背包内的皮肤枪也能报价。冰霜/玻璃等AK和太空LR300的原版皮肤重定向物品，通过原版 `isRedirectOf` 与基础商品匹配，仍须该基础商品明确允许外观皮肤；记录和恢复保留原物品短名、UID及皮肤，不能误扣另一把枪。

单项出售、“全部出售”和清包统一按实际可报价的物品计数。清包仅处理主背包；商店手动出售仍遵守其库存配置。皮肤、短名或物品变化后旧预览失效。

## 新增目录与试价

当前加载的原版物品定义确认 `m16a2` 显示名为M16A2，ID599591861，`userCraftable=false`；有参考材料字段不代表玩家可制作。纠正此前资源快照中其名称仍显示LR300的历史待核状态。M92原已开放12猫币回收，此次修复皮肤和批量计数；不重复添加商品。

新增27项，目录总计177项，默认清包125种。M16试价35，低于M249的40、高于L96的30与LR300的24；供给和收益未实测，不声称稀有性已经定量验证。M16、防弹护甲和基础蓝图碎片默认保留，可手动出售。普通可制作物以已定材料回收值约85%为试价基础，地雷/捕兽夹另取0.2/0.35；本次新增可制作物均未高于可核材料回收值。爆炸投石弹未定价丙烷罐按零计入核价下界，不将其当作已经确认无价值的物品。

| 新增物品/短名 | 每件猫币 | 默认清包 |
| --- | ---: | --- |
| Fire Arrow `arrow.fire` | 0.04 | 出售 |
| Hammerhead Bolt `ballista.bolt.hammerhead` | 0.55 | 出售 |
| Incendiary Bolt `ballista.bolt.incendiary` | 0.23 | 出售 |
| Piercer Bolt `ballista.bolt.piercer` | 0.55 | 出售 |
| Pitchfork Bolt `ballista.bolt.pitchfork` | 0.12 | 出售 |
| Mounted Ballista `ballista.mounted` | 1.63 | 出售 |
| Ballista `ballista.static` | 1.63 | 出售 |
| Ballistic helmet `ballistic.helmet` | 8 | 保留 |
| Ballistic leg armour `ballistic.legarmor` | 10 | 保留 |
| Ballistic vest `ballistic.vest` | 12 | 保留 |
| Basic Blueprint Fragment `basicblueprintfragment` | 0.02 | 保留 |
| Battering Ram `batteringram` | 10.17 | 出售 |
| Catapult `catapult` | 2.32 | 出售 |
| Scattershot `catapult.ammo.boulder` | 0.17 | 出售 |
| Propane Explosive Bomb `catapult.ammo.explosive` | 1.85 | 出售 |
| Firebomb `catapult.ammo.incendiary` | 1.21 | 出售 |
| Roadsign Horse Armor `horse.armor.roadsign` | 1.61 | 出售 |
| High Quality Horse Shoes `horse.shoes.advanced` | 0.34 | 出售 |
| Snow Jacket `jacket.snow` | 0.89 | 出售 |
| Metal Shield `metal.shield` | 1.1 | 出售 |
| Mini Crossbow `minicrossbow` | 0.74 | 出售 |
| Riot Helmet `riot.helmet` | 0.17 | 出售 |
| Salvaged Sword `salvaged.sword` | 0.11 | 出售 |
| Siege Tower `siegetower` | 0.89 | 出售 |
| M16A2 `m16a2` | 35 | 保留 |
| Homemade Landmine `trap.landmine` | 0.2 | 出售 |
| Snap Trap `trap.bear` | 0.35 | 出售 |

## 空投核查依据

使用临时只读审计插件读取当前加载的1307种ItemDefinition，以及 `assets/prefabs/misc/supply drop/supply_drop.prefab` 的LootSpawn图。未生成世界箱子、未填充玩家背包或改奖池，审计插件随后卸载并移除。BetterLoot运行配置对该空投prefab监听关闭；图中可达的63种候选全部有回收出口，原目录覆盖39种、补齐24种。本次图中未见地雷或M16，但服主要求的这两项及捕兽夹仍开放回收。

可达图不等于实测掉落，不含权重、时代过滤、容量或其他条件的概率模拟；攻城物品可能受当前时代限制。这里只开放真实物品的回收出口，不改变掉落或制造规则。候选短名：

`ammo.pistol`, `ammo.pistol.fire`, `ammo.pistol.hv`, `ammo.rifle`, `ammo.rifle.explosive`, `ammo.rifle.hv`, `ammo.rifle.incendiary`, `ammo.shotgun`, `ammo.shotgun.fire`, `ammo.shotgun.slug`, `arrow.fire`, `ballista.bolt.hammerhead`, `ballista.bolt.incendiary`, `ballista.bolt.piercer`, `ballista.bolt.pitchfork`, `ballista.mounted`, `ballista.static`, `ballistic.helmet`, `ballistic.legarmor`, `ballistic.vest`, `basicblueprintfragment`, `batteringram`, `bucket.helmet`, `catapult`, `catapult.ammo.boulder`, `catapult.ammo.explosive`, `catapult.ammo.incendiary`, `chainsaw`, `coffeecan.helmet`, `explosive.satchel`, `explosive.timed`, `gears`, `grenade.f1`, `hoodie`, `horse.armor.roadsign`, `horse.shoes.advanced`, `jacket.snow`, `jackhammer`, `metal.refined`, `metal.shield`, `metalpipe`, `minicrossbow`, `pants`, `pistol.m92`, `pistol.prototype17`, `rifle.lr300`, `rifle.m39`, `rifle.semiauto`, `riot.helmet`, `roadsign.gloves`, `roadsign.jacket`, `roadsign.kilt`, `salvaged.sword`, `scrap`, `sheetmetal`, `shotgun.pump`, `shotgun.spas12`, `siegetower`, `smg.2`, `smg.mp5`, `smg.thompson`, `techparts`, `wood`.

## 技术验证与部署

源码版本ShopRecycling0.2.2，GUIShop保留上游2.4.50版本及本服修改声明。仓库已有未部署的0.2.1皮肤修正和相应测试已审阅并继续完善，未回退。

完整源码对当前Rust/Carbon程序集编译通过；65项隔离行为检查通过，包括普通皮肤、无HeldEntity、混合皮肤“全部出售”、原版重定向皮肤、耐久/配件/弹药、专用非零商品皮肤不能被任意皮肤开关放宽、命名/实例/蓝图保护，以及原有交易和物品栏按钮测试。新增可制作物价格下界与63种空投候选覆盖核查通过。

2026-10-03 21:34（Asia/Shanghai）配置及源码热部署，备份 `backups/economy-v2-20261003T133401Z/`。替换前运行源码为上次部署版本，与本轮开始记录的哈希一致，未覆盖运行端独立修改；后续皮肤重定向补丁另保留中间源码备份。运行核查：`catalog=177 errors=0`、`ready=True healthy=True defaults=125 pending=0`，默认权限与物品栏按钮继续启用。价格、清包名单和皮肤策略均可配置；完整快照见[商品目录](../config-templates/gui-shop/economy-v2-catalog.json)。

实际客户端仍待验收：普通AK和重定向皮肤AK/LR300单项及全部出售、M16与M92手动出售、地雷清包、空投新增普通物的清包，以及混合油井卡和8档挑战烟时不得误售。正常战斗收益继续允许存在；不能以技术核查替代真实供给、战斗成本和套利验收。


## 测试发电机上架

服主确认购买500、满耐久手动回收100猫币，普通玩家开放，默认一键清包保留。此项属于成长经济与家园经营减负：玩家通过战斗、采集或经营积累猫币，购买长期稳定供电设备，支撑照明、种植、电炉和工业线路。供电便利会提高实际经营效率，后续观察生产规模与收入，不以等待或重复操作抵消便利。

商品 `Test Generator`，短名 `electric.generator.small`，ID `-295829489`，放在“经营补给”，原有四种种子继续保留。购买按钮1/3/10，回收按钮1/3/10；皮肤可接受普通外观变化，特殊命名、蓝图与实例数据仍由现有安全回收流程保护。回收沿用装备耐久折价、预览确认和持久化账本，不直接使用旧的占位价1。普通玩家沿用 `guishop.use`，没有管理员免费购买或特殊权限。

目录快照version4、178项回收、125种默认清包；价格、购买开关和清包名单继续可配置。生成工具支持“经营补给”分组，重新生成时保留原种子商品，配置重复生成核查通过。本次仅增量改动运行配置中的测试发电机、经营补给分类与安全回收键，不执行整表覆盖；其他商品、油井卡与挑战烟、清包设置和插件源码未改。

2026-10-03 21:55（Asia/Shanghai）备份 `backups/test-generator-20261003T135550Z/GUIShop.json` 后原子替换配置并重载GUIShop。重载后 `catalog=178 errors=0`、`ready=True healthy=True default_access=True defaults=125 pending=0`。备份与当前配置逐字段比较确认只改上述三处，清包配置哈希不变。

实际普通玩家购买、取回已部署设备后手动出售及耐久折价仍待游戏内验收。500/100为服主批准的试营业价格，不代表已经实测购买所需时长或长期经营收益。
