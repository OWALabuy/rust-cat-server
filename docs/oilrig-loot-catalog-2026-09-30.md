# 本机油井科学家与密码箱掉落候选明细

日期：2026-09-30。只读资源与配置核查，不是运行服逐项抽样、价格表或上架状态。接[武直/坦克明细](combat-loot-catalog-2026-09-30.md)和[经济回收目录](design/38-loot-buyback-catalog.md)。

运行 OilRigWaves 配置的新增活动箱为 `codelockedhackablecrate`，原生主箱为 `codelockedhackablecrate_oilrig`，增援为 `scientistnpc_heavy`。普通原生科学家单列 `scientistnpc_oilrig`。两个箱预制体本轮展开的候选集合相同，但不能据此宣布实机数量/概率完全相同。

本轮从本机 assets、content 与 items bundle 展开正概率/次数/权重路径。**尚未套运行时 era/gamemode 过滤，尚未模拟容量**；密码箱有只用于特定时代的槽位，部分开发/变体物品的显示名和短名不一致。列为候选不表示当前一定掉落，更不代表已批准回收。不得把本表所有短名直接导入商店。

原生/新增密码箱及两种科学家的 BetterLoot 配置监听均为 false。本轮没有重新核在线加载或其他插件最终干预。卡插件的额外油井卡不包含在本表，正式发卡仍须独立验收。

重甲列“配装条件”表示仅对应装备型NPC有额外槽位：Minigun对应 HeavyScientistMinigun，军用喷火器对应 HeavyScientistFlamer；这两项各有20%槽位参数，不是所有重甲均20%掉落。普通5.56弹还可从其它无配装限制的路径取得。

原始候选数：普通科学家211、重甲科学家151、两种密码箱各154；油井合并267，与原四类合并272。

| 本机英文名称 | 短名 | 普通科学家 | 重甲科学家 | 密码箱（主/新增） | 玩家可制造 |
| --- | --- | --- | --- | --- | --- |
| Research Paper | `advancedblueprintfragment` | — | — | 有 | 否/无配方 |
| MLRS Aiming Module | `aiming.module.mlrs` | — | — | 有 | 否/无配方 |
| 40mm Shotgun Round | `ammo.grenadelauncher.buckshot` | — | 有 | — | 否/无配方 |
| 40mm HE Grenade | `ammo.grenadelauncher.he` | — | 有 | — | 否/无配方 |
| 40mm Smoke Grenade | `ammo.grenadelauncher.smoke` | — | 有 | — | 否/无配方 |
| Pistol Bullet | `ammo.pistol` | 有 | 有 | — | 是 |
| Incendiary Pistol Bullet | `ammo.pistol.fire` | 有 | 有 | — | 是 |
| HV Pistol Ammo | `ammo.pistol.hv` | 有 | 有 | — | 是 |
| 5.56 Rifle Ammo | `ammo.rifle` | 有 | 有 | 有 | 是 |
| Explosive 5.56 Rifle Ammo | `ammo.rifle.explosive` | 有 | 有 | 有 | 是 |
| HV 5.56 Rifle Ammo | `ammo.rifle.hv` | 有 | 有 | 有 | 是 |
| Incendiary 5.56 Rifle Ammo | `ammo.rifle.incendiary` | 有 | 有 | 有 | 是 |
| Rocket | `ammo.rocket.basic` | — | — | 有 | 是 |
| 12 Gauge Buckshot | `ammo.shotgun` | 有 | 有 | — | 是 |
| 12 Gauge Incendiary Shell | `ammo.shotgun.fire` | 有 | 有 | — | 是 |
| 12 Gauge Slug | `ammo.shotgun.slug` | 有 | 有 | — | 是 |
| Fire Arrow | `arrow.fire` | — | — | 有 | 是 |
| Auto Turret | `autoturret` | 有 | 有 | 有 | 是 |
| Salvaged Axe | `axe.salvaged` | 有 | 有 | 有 | 是 |
| Hammerhead Bolt | `ballista.bolt.hammerhead` | — | — | 有 | 是 |
| Incendiary Bolt | `ballista.bolt.incendiary` | — | — | 有 | 是 |
| Piercer Bolt | `ballista.bolt.piercer` | — | — | 有 | 是 |
| Pitchfork Bolt | `ballista.bolt.pitchfork` | — | — | 有 | 是 |
| Mounted Ballista | `ballista.mounted` | 有 | 有 | 有 | 是 |
| Ballista | `ballista.static` | 有 | 有 | 有 | 是 |
| Heavy Plate Helmet | `ballistic.helmet` | — | — | 有 | 否/无配方 |
| Road Sign Kilt | `ballistic.legarmor` | — | — | 有 | 否/无配方 |
| Metal Chest Plate | `ballistic.vest` | — | — | 有 | 否/无配方 |
| Bandage | `bandage` | 有 | 有 | — | 是 |
| Concrete Barricade | `barricade.concrete` | 有 | 有 | 有 | 是 |
| Metal Barricade | `barricade.metal` | 有 | 有 | 有 | 是 |
| Sandbag Barricade | `barricade.sandbags` | 有 | — | — | 是 |
| Barbed Wooden Barricade | `barricade.woodwire` | 有 | — | — | 是 |
| Battering Ram | `batteringram` | 有 | 有 | 有 | 是 |
| Hide Pants | `bdu.pants` | — | 有 | — | 否/无配方 |
| Shirt | `bdu.shirt` | — | 有 | — | 否/无配方 |
| Bed | `bed` | 有 | — | — | 是 |
| Beehive | `beehive` | 有 | — | — | 是 |
| Boomerang | `boomerang` | 有 | — | — | 是 |
| Compound Bow | `bow.compound` | 有 | — | — | 是 |
| Bucket Helmet | `bucket.helmet` | 有 | — | — | 是 |
| Catapult | `catapult` | 有 | 有 | 有 | 是 |
| Scattershot | `catapult.ammo.boulder` | — | — | 有 | 是 |
| Propane Explosive Bomb | `catapult.ammo.explosive` | — | — | 有 | 是 |
| Firebomb | `catapult.ammo.incendiary` | — | — | 有 | 是 |
| CCTV Camera | `cctv.camera` | 有 | 有 | 有 | 否/无配方 |
| Ceiling Light | `ceilinglight` | 有 | — | — | 是 |
| Chainsaw | `chainsaw` | 有 | 有 | 有 | 是 |
| Chair | `chair` | 有 | — | — | 是 |
| Chicken Coop | `chickencoop` | 有 | — | — | 是 |
| Asbestos Armor Insert | `clothing.mod.armorinsert_asbestos` | 有 | 有 | 有 | 是 |
| Lead Armor Insert | `clothing.mod.armorinsert_lead` | 有 | 有 | 有 | 是 |
| Metal Armor Insert | `clothing.mod.armorinsert_metal` | — | — | 有 | 否/无配方 |
| Wooden Armor Insert | `clothing.mod.armorinsert_wood` | 有 | — | — | 是 |
| Coffee Can Helmet | `coffeecan.helmet` | 有 | 有 | 有 | 是 |
| Computer Station | `computerstation` | 有 | 有 | 有 | 是 |
| Cooking Workbench | `cookingworkbench` | 有 | — | — | 是 |
| Armored Double Door | `door.double.hinged.toptier` | — | 有 | 有 | 是 |
| Armored Door | `door.hinged.toptier` | — | 有 | 有 | 是 |
| Drone | `drone` | 有 | 有 | 有 | 是 |
| Drop Box | `dropbox` | 有 | — | — | 是 |
| AND Switch | `electric.andswitch` | 有 | 有 | 有 | 是 |
| Audio Alarm | `electric.audioalarm` | 有 | — | — | 是 |
| Large Rechargeable Battery | `electric.battery.rechargable.large` | 有 | 有 | 有 | 是 |
| Medium Rechargeable Battery | `electric.battery.rechargable.medium` | 有 | 有 | 有 | 是 |
| Small Rechargeable Battery | `electric.battery.rechargable.small` | 有 | — | — | 是 |
| Blocker | `electric.blocker` | 有 | — | — | 是 |
| Button | `electric.button` | 有 | — | — | 是 |
| Counter | `electric.counter` | 有 | 有 | 有 | 是 |
| Digital Clock | `electric.digitalclock` | 有 | 有 | 有 | 是 |
| Door Controller | `electric.doorcontroller` | 有 | — | — | 是 |
| Flasher Light | `electric.flasherlight` | 有 | — | — | 是 |
| Small Generator | `electric.fuelgenerator.small` | 有 | 有 | 有 | 是 |
| Electric Furnace | `electric.furnace` | 有 | 有 | 有 | 是 |
| HBHF Sensor | `electric.hbhfsensor` | 有 | 有 | 有 | 是 |
| Electric Heater | `electric.heater` | 有 | — | — | 是 |
| Laser Detector | `electric.laserdetector` | 有 | 有 | 有 | 是 |
| OR Switch | `electric.orswitch` | 有 | — | — | 是 |
| Pressure Pad | `electric.pressurepad` | 有 | — | — | 是 |
| RAND Switch | `electric.random.switch` | 有 | 有 | 有 | 是 |
| RF Broadcaster | `electric.rf.broadcaster` | 有 | 有 | 有 | 是 |
| RF Receiver | `electric.rf.receiver` | 有 | 有 | 有 | 是 |
| Seismic Sensor | `electric.seismicsensor` | 有 | 有 | 有 | 是 |
| Siren Light | `electric.sirenlight` | 有 | — | — | 是 |
| Large Solar Panel | `electric.solarpanel.large` | 有 | — | — | 是 |
| Splitter | `electric.splitter` | 有 | — | — | 是 |
| Sprinkler | `electric.sprinkler` | 有 | — | — | 是 |
| Switch | `electric.switch` | 有 | — | — | 是 |
| Tesla Coil | `electric.teslacoil` | 有 | 有 | 有 | 是 |
| Timer | `electric.timer` | 有 | — | — | 是 |
| XOR Switch | `electric.xorswitch` | 有 | — | — | 是 |
| Electrical Branch | `electrical.branch` | 有 | — | — | 是 |
| Root Combiner | `electrical.combiner` | 有 | — | — | 是 |
| Memory Cell | `electrical.memorycell` | 有 | 有 | 有 | 是 |
| Elevator | `elevator` | 有 | 有 | 有 | 是 |
| Satchel Charge | `explosive.satchel` | 有 | — | 有 | 是 |
| Timed Explosive Charge | `explosive.timed` | — | 有 | 有 | 是 |
| Explosives | `explosives` | — | 有 | 有 | 是 |
| Flame Thrower | `flamethrower` | 有 | 有 | 有 | 是 |
| Flame Turret | `flameturret` | 有 | — | — | 是 |
| Flare | `flare` | 有 | — | — | 是 |
| Floor grill | `floor.grill` | 有 | — | — | 是 |
| Ladder Hatch | `floor.ladder.hatch` | 有 | 有 | 有 | 是 |
| Ladder Hatch | `floor.ladder.hatch.toptier` | — | 有 | — | 是 |
| Floor triangle grill | `floor.triangle.grill` | 有 | — | — | 是 |
| Triangle Ladder Hatch | `floor.triangle.ladder.hatch` | 有 | 有 | 有 | 是 |
| Triangle Ladder Hatch | `floor.triangle.ladder.hatch.toptier` | — | 有 | — | 是 |
| Fluid Combiner | `fluid.combiner` | 有 | — | — | 是 |
| Fluid Splitter | `fluid.splitter` | 有 | — | — | 是 |
| Fluid Switch & Pump | `fluid.switch` | 有 | — | — | 是 |
| Fridge | `fridge` | 有 | — | — | 是 |
| Large Furnace | `furnace.large` | 有 | 有 | 有 | 是 |
| Electric Fuse | `fuse` | 有 | — | — | 否/无配方 |
| High External Stone Gate | `gates.external.high.stone` | 有 | 有 | 有 | 是 |
| High External Wooden Gate | `gates.external.high.wood` | 有 | — | — | 是 |
| Gears | `gears` | 有 | — | 有 | 是 |
| Wind Turbine | `generator.wind.scrap` | 有 | 有 | 有 | 是 |
| Beancan Grenade | `grenade.beancan` | 有 | 有 | — | 是 |
| Bee Grenade | `grenade.bee` | 有 | — | — | 是 |
| F1 Grenade | `grenade.f1` | 有 | 有 | 有 | 是 |
| Flashbang | `grenade.flashbang` | 有 | 有 | 有 | 是 |
| Molotov Cocktail | `grenade.molotov` | 有 | 有 | 有 | 是 |
| Smoke Grenade | `grenade.smoke` | 有 | 有 | 有 | 是 |
| Shotgun Trap | `guntrap` | 有 | — | — | 是 |
| Hot Air Balloon Armor | `hab.armor` | 有 | — | — | 是 |
| Salvaged Hammer | `hammer.salvaged` | 有 | — | — | 是 |
| Handcuffs | `handcuffs` | 有 | 有 | 有 | 是 |
| Miners Hat | `hat.miner` | 有 | — | — | 是 |
| Hatchet | `hatchet` | 有 | — | — | 是 |
| Hazmat Suit | `hazmatsuit` | 有 | 有 | 有 | 是 |
| Heavy Plate Helmet | `heavy.plate.helmet` | 有 | 有 | 有 | 是 |
| Heavy Plate Jacket | `heavy.plate.jacket` | 有 | 有 | 有 | 是 |
| Heavy Plate Pants | `heavy.plate.pants` | 有 | 有 | 有 | 是 |
| HMLMG | `hmlmg` | — | 有 | 有 | 是 |
| Homing Missile Launcher | `homingmissile.launcher` | 有 | 有 | 有 | 是 |
| Hoodie | `hoodie` | 有 | 有 | 有 | 是 |
| Hopper | `hopper` | 有 | — | — | 是 |
| Roadsign Horse Armor | `horse.armor.roadsign` | 有 | 有 | 有 | 是 |
| High Quality Horse Shoes | `horse.shoes.advanced` | 有 | 有 | 有 | 是 |
| Salvaged Icepick | `icepick.salvaged` | 有 | 有 | 有 | 是 |
| Industrial Combiner | `industrial.combiner` | 有 | — | — | 是 |
| Industrial Conveyor | `industrial.conveyor` | 有 | — | — | 是 |
| Industrial Crafter | `industrial.crafter` | 有 | 有 | 有 | 是 |
| Industrial Splitter | `industrial.splitter` | 有 | — | — | 是 |
| Engineering Workbench | `iotable` | 有 | — | — | 是 |
| Jacket | `jacket` | 有 | — | — | 是 |
| Snow Jacket | `jacket.snow` | 有 | — | — | 是 |
| Jackhammer | `jackhammer` | — | — | 有 | 否/无配方 |
| Kayak | `kayak` | 有 | — | — | 是 |
| Combat Knife | `knife.combat` | 有 | — | — | 是 |
| Wooden Ladder | `ladder.wooden.wall` | 有 | — | — | 是 |
| Large Medkit | `largemedkit` | 有 | 有 | 有 | 是 |
| Locker | `locker` | 有 | 有 | 有 | 是 |
| Longsword | `longsword` | 有 | 有 | 有 | 是 |
| Low Grade Fuel | `lowgradefuel` | — | 有 | — | 是 |
| LR-300 Assault Rifle | `m16a2` | — | — | 有 | 否/无配方 |
| Mace | `mace` | 有 | — | — | 是 |
| Metal Detector | `metal.detector` | 有 | — | — | 是 |
| Metal Facemask | `metal.facemask` | — | 有 | 有 | 是 |
| Metal Chest Plate | `metal.plate.torso` | — | 有 | 有 | 是 |
| High Quality Metal | `metal.refined` | 有 | 有 | 有 | 否/无配方 |
| Metal Shield | `metal.shield` | 有 | 有 | 有 | 是 |
| Metal Pipe | `metalpipe` | 有 | 有 | 有 | 是 |
| Metal Spring | `metalspring` | 有 | — | — | 是 |
| Military Flame Thrower | `military flamethrower` | — | 配装条件 | — | 否/无配方 |
| Mini Crossbow | `minicrossbow` | 有 | — | 有 | 是 |
| Minigun | `minigun` | — | 配装条件 | 有 | 否/无配方 |
| Mixing Table | `mixingtable` | 有 | — | — | 是 |
| Modular Car Lift | `modularcarlift` | 有 | 有 | 有 | 是 |
| Multiple Grenade Launcher | `multiplegrenadelauncher` | — | 有 | — | 否/无配方 |
| Night Vision Goggles | `nightvisiongoggles` | 有 | 有 | 有 | 是 |
| Pants | `pants` | 有 | — | — | 是 |
| Parachute | `parachute` | 有 | 有 | 有 | 是 |
| Pickaxe | `pickaxe` | 有 | — | — | 是 |
| M92 Pistol | `pistol.m92` | — | 有 | — | 否/无配方 |
| Prototype 17 | `pistol.prototype17` | — | 有 | — | 否/无配方 |
| Python Revolver | `pistol.python` | 有 | 有 | 有 | 是 |
| Revolver | `pistol.revolver` | 有 | — | — | 是 |
| Semi-Automatic Pistol | `pistol.semiauto` | 有 | 有 | 有 | 是 |
| Powered Water Purifier | `powered.water.purifier` | 有 | 有 | 有 | 是 |
| Prisoner Hood | `prisonerhood` | 有 | — | — | 是 |
| PTZ CCTV Camera | `ptz.cctv.camera` | 有 | 有 | 有 | 是 |
| Reinforced Wooden Shield | `reinforced.wooden.shield` | 有 | — | — | 是 |
| High Caliber Revolver | `revolver.hc` | 有 | 有 | 有 | 是 |
| RF Transmitter | `rf.detonator` | 有 | 有 | 有 | 是 |
| RF Pager | `rf_pager` | 有 | 有 | 有 | 是 |
| Assault Rifle | `rifle.ak` | — | 有 | 有 | 是 |
| Bolt Action Rifle | `rifle.bolt` | — | 有 | 有 | 是 |
| L96 Rifle | `rifle.l96` | — | 有 | 有 | 否/无配方 |
| LR-300 Assault Rifle | `rifle.lr300` | — | 有 | 有 | 否/无配方 |
| M39 Rifle | `rifle.m39` | — | 有 | — | 否/无配方 |
| Semi-Automatic Rifle | `rifle.semiauto` | 有 | 有 | 有 | 是 |
| SKS | `rifle.sks` | — | 有 | 有 | 是 |
| Rifle Body | `riflebody` | 有 | 有 | 有 | 否/无配方 |
| Riot Helmet | `riot.helmet` | 有 | — | — | 是 |
| Road Sign Gloves | `roadsign.gloves` | 有 | 有 | 有 | 是 |
| Road Sign Jacket | `roadsign.jacket` | 有 | 有 | 有 | 是 |
| Road Sign Kilt | `roadsign.kilt` | 有 | 有 | 有 | 是 |
| Road Signs | `roadsigns` | 有 | — | — | 是 |
| Rocket Launcher | `rocket.launcher` | 有 | 有 | 有 | 是 |
| Salvaged Cleaver | `salvaged.cleaver` | 有 | — | — | 是 |
| Salvaged Sword | `salvaged.sword` | 有 | — | 有 | 是 |
| Scrap | `scrap` | — | — | 有 | 否/无配方 |
| Search Light | `searchlight` | 有 | 有 | 有 | 是 |
| Semi Automatic Body | `semibody` | 有 | — | — | 否/无配方 |
| Sheet Metal | `sheetmetal` | 有 | — | 有 | 否/无配方 |
| Shirt | `shirt.collared` | 有 | — | — | 是 |
| Boots | `shoes.boots` | 有 | 有 | 有 | 是 |
| Double Barrel Shotgun | `shotgun.double` | 有 | 有 | — | 是 |
| M4 Shotgun | `shotgun.m4` | — | 有 | 有 | 否/无配方 |
| Pump Shotgun | `shotgun.pump` | 有 | 有 | 有 | 是 |
| Spas-12 Shotgun | `shotgun.spas12` | — | 有 | — | 否/无配方 |
| Waterpipe Shotgun | `shotgun.waterpipe` | 有 | — | — | 是 |
| Metal horizontal embrasure | `shutter.metal.embrasure.a` | 有 | 有 | 有 | 是 |
| Metal Vertical embrasure | `shutter.metal.embrasure.b` | 有 | 有 | 有 | 是 |
| Siege Tower | `siegetower` | 有 | — | 有 | 是 |
| Diver propulsion vehicle | `skidoo` | 有 | 有 | 有 | 是 |
| Small Oil Refinery | `small.oil.refinery` | 有 | 有 | 有 | 是 |
| Smart Alarm | `smart.alarm` | 有 | 有 | 有 | 是 |
| Smart Switch | `smart.switch` | 有 | 有 | 有 | 是 |
| Custom SMG | `smg.2` | 有 | 有 | 有 | 是 |
| MP5A4 | `smg.mp5` | — | 有 | 有 | 是 |
| Thompson | `smg.thompson` | 有 | 有 | 有 | 是 |
| SMG Body | `smgbody` | 有 | 有 | 有 | 否/无配方 |
| Speargun | `speargun` | 有 | — | — | 是 |
| Storage Monitor | `storage.monitor` | 有 | 有 | 有 | 是 |
| Storage Adaptor | `storageadaptor` | 有 | — | — | 是 |
| Supply Signal | `supply.signal` | 有 | 有 | 有 | 否/无配方 |
| Medical Syringe | `syringe.medical` | 有 | 有 | 有 | 是 |
| Handmade SMG | `t1_smg` | 有 | — | — | 是 |
| Reactive Target | `target.reactive` | 有 | — | — | 是 |
| Targeting Computer | `targeting.computer` | 有 | 有 | 有 | 否/无配方 |
| Tech Trash | `techparts` | 有 | 有 | 有 | 否/无配方 |
| Telephone | `telephone` | 有 | — | — | 是 |
| Tin Can Alarm | `tincan.alarm` | 有 | — | — | 是 |
| Snap Trap | `trap.bear` | 有 | — | — | 是 |
| Homemade Landmine | `trap.landmine` | 有 | 有 | 有 | 是 |
| T-Shirt | `tshirt` | 有 | — | — | 是 |
| Longsleeve T-Shirt | `tshirt.long` | 有 | — | — | 是 |
| High External Wooden Wall | `wall.external.high` | 有 | — | — | 是 |
| High External Stone Wall | `wall.external.high.stone` | 有 | 有 | 有 | 是 |
| Prison Cell Wall | `wall.frame.cell` | 有 | 有 | 有 | 是 |
| Prison Cell Gate | `wall.frame.cell.gate` | 有 | 有 | 有 | 是 |
| Chainlink Fence | `wall.frame.fence` | 有 | — | — | 是 |
| Chainlink Fence Gate | `wall.frame.fence.gate` | 有 | — | — | 是 |
| Garage Door | `wall.frame.garagedoor` | 有 | 有 | 有 | 是 |
| Metal Window Bars | `wall.window.bars.metal` | 有 | — | — | 是 |
| Reinforced Glass Window | `wall.window.bars.toptier` | — | 有 | 有 | 是 |
| Strengthened Glass Window | `wall.window.glass.reinforced` | 有 | 有 | 有 | 是 |
| Watch Tower | `watchtower.wood` | 有 | — | — | 是 |
| Large Water Catcher | `water.catcher.large` | 有 | 有 | 有 | 是 |
| Small Water Catcher | `water.catcher.small` | 有 | — | — | 是 |
| Water Pump | `waterpump` | 有 | 有 | 有 | 是 |
| Variable Zoom Scope | `weapon.mod.8x.scope` | — | 有 | — | 否/无配方 |
| Burst Module | `weapon.mod.burstmodule` | — | — | 有 | 否/无配方 |
| Extended Magazine | `weapon.mod.extendedmags` | 有 | 有 | 有 | 是 |
| Weapon flashlight | `weapon.mod.flashlight` | 有 | — | — | 是 |
| Gas Compression Overdrive | `weapon.mod.gascompressionovedrive` | 有 | 有 | 有 | 是 |
| Holosight | `weapon.mod.holosight` | 有 | 有 | 有 | 是 |
| Weapon Lasersight | `weapon.mod.lasersight` | — | 有 | 有 | 是 |
| Muzzle Boost | `weapon.mod.muzzleboost` | 有 | 有 | 有 | 是 |
| Muzzle Brake | `weapon.mod.muzzlebrake` | 有 | 有 | 有 | 是 |
| Military Silencer | `weapon.mod.silencer` | — | 有 | — | 否/无配方 |
| 8x Zoom Scope | `weapon.mod.small.scope` | — | 有 | 有 | 是 |
| Wood | `wood` | — | — | 有 | 否/无配方 |
| Accelerated Workbench Upgrade | `workbench.upgrade.accelerated` | — | — | 有 | 否/无配方 |
| Salvage Workbench Upgrade | `workbench.upgrade.salvage` | — | — | 有 | 否/无配方 |
