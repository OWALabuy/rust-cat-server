# 铁路车厢清理：TruePVE规则与早期高速火箭方案

**最新决定：服主随后允许玩家用任何武器伤害车厢，采用TruePVE规则，TrainRocketDamage已撤下。以下高速火箭专用方案是切换前历史记录。**

2026-10-03，服主要求玩家可用高速火箭销毁拉矿车时顺带挂上的多余车厢。属于便利减负及基础保护边界调整，使用原版火箭成本、伤害、车厢生命和死亡流程，不新增奖励或免费清理命令。

## 原因与现有能力

运行TruePVE 2.4.4默认规则集defaultAllowDamage=false，未配置玩家伤害普通铁路车辆的允许规则。其AllowDamage先查询CanEntityTakeDamage，bool true允许该次命中；实体组规则无法只区分玩家高速火箭，因此没有扩大players对全部车辆或全部武器的伤害规则。

本机Assembly-CSharp.dll核验TimedExplosive.Explode和DamageUtil.RadiusDamage：火箭命中信息的Initiator为creatorEntity，WeaponPrefab为LookupPrefab结果；据此要求真人BasePlayer发射来源及精确rocket_hv预制体。TrainCar.Hurt保留原生新生成保护，OnDied保留原生爆炸死亡路径。ArmoredTrainEvent在Spawn前给车体非零OwnerID归属token，不能放行此类车厢。

## 实现与范围

本服独立小插件TrainRocketDamage 0.1.0，源码src/plugins/TrainRocketDamage.cs。只对OwnerID=0的TrainCar且非TrainEngine返回true，来源须非NPC玩家、WeaponPrefab精确为assets/prefabs/ammo/rocket/rocket_hv.prefab；其余返回null交给原保护处理。普通红火箭、燃烧火箭、C4、枪械、NPC与碰撞不获得额外许可。车头、活动车厢、有归属车厢、乘员与附近建筑不新增伤害许可。普通车厢即使被玩家挂在一起仍属原生无OwnerID车辆，受爆炸范围影响，清理前应脱钩并远离需要保留的车厢。没有管理员绕过，也不改变伤害量、消耗、掉落或权限。

启动只读核验高速火箭prefab存在且含TimedExplosive，缺失时不启用例外。无定时扫描、数据文件和新增配置。回退卸载并撤下carbon/plugins/TrainRocketDamage.cs即可，TruePVE规则未改。

## 验证与部署

23项生产源码替身检查通过：玩家高速对普通车厢放行、原伤害未改，车头/活动token/玩家归属车厢/非车厢目标/玩家目标/NPC/未知攻击者/其他火箭/缺失字段/卸载及prefab不匹配均不放行。对当前Rust/Carbon DLL离线编译通过，环境保留原有MSB3277程序集警告。

部署前确认源码及运行端均不存在同名插件；备份新源码和TruePVE配置基线到被忽略的backups/train-hv-damage-*。2026-10-03 16:29:42日志确认插件加载及HV预制体核验成功、例外启用。运行源与开发源逐字一致，TruePVE配置与部署前基线一致。没有生成测试车厢、发放弹药或攻击现有车辆。

状态：需求确认、实现、离线技术验证及部署完成；真实普通玩家高速命中、车厢扣血/炸毁、溅射下其他目标保护的游戏内验收仍待完成。保持原生火箭伤害衰减及车厢防御，不保证每节固定几发。

## 改用TruePVE规则（2026-10-03追加确认）

服主明确要求撤下小插件，并允许玩家任何武器伤害车厢。新增rail_wagons实体组，members=TrainCar, TrainCarUnloadable, TrainCarUnloadableLoot，exclusions=TrainEngine；默认规则集追加players can hurt rail_wagons。TruePVE通过LookupPrefab的实际GetType().Name和ShortPrefabName精确匹配成员，不按继承层级自动纳入派生类，因此三种车厢类均需列出。车头不在组内；NPC、碰撞不增加许可。伤害衰减、耐久、毁坏产物继续原版；火箭、C4、枪械等玩家武器均获得同一许可。TruePVE规则不能按OwnerID筛选车厢，此次普通玩家已挂接或正在使用的车厢也在范围内，符合任何武器清理普通车厢的最新范围。

活动保护核验：运行ArmoredTrainEvent已加载，其CanEntityTakeDamage及OnEntityTakeDamage对Engine/Wagon持续拒绝伤害；前者在TruePVE规则评估前执行，后者清空伤害。此轮不改活动代码，不重载活动插件。TruePVE变更只有新增组及新增一条规则，去掉两项后与原配置完全相等；其他PVE、种植盆和车辆保护不改。

退役：TrainRocketDamage没有玩家命令、权限、配置或持久化数据。备份源码、运行插件、旧测试与TruePVE前后配置至被忽略的backups/truepve-wagon-rule-*；移除运行及开发插件，并撤下仅针对旧高速火箭限定的测试工具。模板提供合并片段，不提交真实运行配置。

验收边界：规则成员和默认规则范围已核验，运行加载待本次切换后记录；真实普通玩家用各类武器扣血、炸毁及活动列车仍受保护需游戏内确认。枪械造成的死亡是否立即移除车厢沿用TrainCar原生死亡逻辑，不能将允许扣血等同所有武器立即清除残骸。

切换结果：2026-10-03 16:53:35，车队正常到达无人认领累计1小时并撤离后重载TruePVE。日志确认TruePVE 2.4.4重新加载；重新读取运行配置验证仅有rail_wagons组与players can hurt rail_wagons规则两项增加。随后撤下旧插件及其开发源码/专用测试。未发测试物品、未攻击或删除现有车厢。玩法依赖重载期间按各组件原有暂停/恢复逻辑处理，真实玩家扣血和活动保护仍待游戏内验收。
