# 一键清包默认名单扩充：军用枪与防弹护甲（2026-10-04）

状态：服主确认，配置已改并提交，尚未部署。仅新增默认清包范围，回收价沿用、不新增购买价。承接[经济扩充记录](economy-loot-extension-2026-10-03.md)。

玩家问题：LR300、M39、M92、Prototype 17、M4 霰弹枪、SPAS-12、M16A2 以及防弹护甲三件套（玩家所称四级头/甲/护裙）此前不能一键清包，需要逐件手动出售。这些不可制造军用装备原本按[经济首轮试算](design/39-economy-first-pass.md)设为“默认保留、可主动出售”，本轮按服主要求改为默认清包。

## 改动内容

仅将下列 10 项 `cleanup` 由 false 改为 true（纳入一键清包）。商店回收价沿用，不新增购买价：

| 物品 | 短名 | 回收价(沿用) |
| --- | --- | ---: |
| LR-300 Assault Rifle | `rifle.lr300` | 24 |
| M39 Rifle | `rifle.m39` | 20 |
| M92 Pistol | `pistol.m92` | 12 |
| Prototype 17 | `pistol.prototype17` | 15 |
| M4 Shotgun | `shotgun.m4` | 25 |
| Spas-12 Shotgun | `shotgun.spas12` | 18 |
| Ballistic helmet（四级头） | `ballistic.helmet` | 8 |
| Ballistic leg armour（四级护裙） | `ballistic.legarmor` | 10 |
| Ballistic vest（四级甲） | `ballistic.vest` | 12 |
| M16A2 | `m16a2` | 35 |

`pistol.python` 本已默认清包，未重复改动。M249、L96、Minigun、多发榴弹枪、C4/火箭、医疗、普通卡、基础资源等仍保持默认保留或排除，不在本次清包范围。

## 技术验证

目录 `economy-v2-catalog.json` 178 项，默认清包由 125 种增至 135 种；`config-templates/shop-recycling/ShopRecycling.json` 的 `DefaultSellShortnames` 与目录 `cleanup` 名单逐项一致，`Enabled` 保持 false。`python3 tools/check-repo.py` 通过。运行端配置与插件未改动、未部署。

## 待办

部署需 `python3 tools/economy_v2_config.py --apply` 生成 `carbon/configs/GUIShop.json` 与 `carbon/configs/ShopRecycling.json` 后重载。实际清包、耐久折价、带配件/弹药枪的保留仍待部署后游戏内验收。
