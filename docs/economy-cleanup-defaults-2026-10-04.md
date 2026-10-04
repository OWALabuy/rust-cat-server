# 一键清包默认名单扩充：军用枪与防弹护甲（2026-10-04）

状态：服主确认，配置已改并提交，已于 2026-10-04 部署。仅新增默认清包范围，回收价沿用、不新增购买价。承接[经济扩充记录](economy-loot-extension-2026-10-03.md)。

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

目录 `economy-v2-catalog.json` 178 项，默认清包由 125 种增至 135 种；`config-templates/shop-recycling/ShopRecycling.json` 的 `DefaultSellShortnames` 与目录 `cleanup` 名单逐项一致，`Enabled` 保持 false。`python3 tools/check-repo.py` 通过。

## 部署

2026-10-04 12:52（UTC，Asia/Shanghai 20:52）备份 `backups/cleanup-defaults-20261004T125222Z/ShopRecycling.json` 后，仅原子替换运行端 `carbon/configs/ShopRecycling.json` 的 `DefaultSellShortnames`（125→135，新增 10 项、无删除），`Enabled=True` 及其余字段不变，`GUIShop.json` 未动。随后 `c.reload ShopRecycling`，回读 `recycling.status`：`enabled=True ready=True healthy=True default_access=True defaults=135 pending=0`。

未使用 `--apply` 全量重生成：生成器 `tools/economy_v2_config.py` 硬编码的「经营补给」分类说明不含关门器，直接重生成会把 2026-10-04 关门器部署时手动写入的「关门器5猫币/个，仅购买。发电机与关门器不参与一键清包」回退。本次改动只涉及清包名单，故只改 `ShopRecycling.json`，避免覆盖运行端说明。

## 待办

实际清包、耐久折价、带配件/弹药枪的保留仍待部署后游戏内验收。生成器「经营补给」说明与运行端已漂移（缺少关门器描述），下次需全量重生成 `GUIShop.json` 前应先同步该说明，否则会回退关门器描述。
