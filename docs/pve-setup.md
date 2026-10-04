# 公共 PVE 基础插件配置

更新时间：2026-09-22（Asia/Shanghai）

## 安装来源与版本

所有插件均直接取自 uMod 官方下载端点，未使用第三方整合包。

| 插件 | 版本 | 官方页面 | 已安装源码 SHA-256 |
| --- | --- | --- | --- |
| TruePVE | 2.4.4 | https://umod.org/plugins/true-pve | `c865254879fc68347dd719bafadd5805b7bfa55fc577076119fc722e0968f3e8` |
| PreventLooting | 1.16.1 | https://umod.org/plugins/prevent-looting | `aeaf496f99aa443667de17ba3c9517b62fa8bfe1f752d9d50ded1d2480da7c56` |
| Zone Manager | 3.1.14 | https://umod.org/plugins/zone-manager | `31e7c04dc05696ef58b16d01175a06f7e0d5b2b84a5025174d60502d33f38a01` |
| Admin Logger | 2.4.2 | https://umod.org/plugins/admin-logger | `16872f9ce80ea08e7b85f8c1beb0a17667d439497152d8f7b3e28943551284d0` |
| Remover Tool | 4.3.48 | https://umod.org/plugins/remover-tool | `de91ecdc5de0cd41c35afa46d27887c17b1d46b8da76e221dead10f8a1a9b3fc` |
| Better Chat | 5.2.15 | https://umod.org/plugins/better-chat | `407cb72a2a5d3d9c995784731ee9523acad2b52d20f3a6a0436ff1c8fec2a6ba` |

源码安装在 `carbon/plugins/`。安装前状态备份在 `backups/pve-foundation-20260922-004053/`，该目录不参与 Carbon 自动加载。

## 当前策略

- `server.pve false` 已写入 `server/public/cfg/server.cfg`，并在当前运行实例实时生效。伤害规则由 TruePVE 管理。
- TruePVE 使用官方默认 PVE 规则集作为基线：阻止玩家互伤与玩家破坏基地，禁止杀死睡眠玩家；保留玩家攻击 NPC、NPC 攻击玩家以及资源采集。原生队伍共享开启，Friends/Clans 集成关闭。
- 2026-09-25 针对陌生人播种、收获他人种植盆的反馈，运行配置启用 `Prevent non-ally from looting planters`；规则按种植盆所在工具柜的授权判断，详情与验证边界见 [种植盆保护记录](planter-protection-2026-09-25.md)。
- PreventLooting 全局保护陌生玩家的箱子、熔炉、尸体、睡眠角色和掉落背包，也阻止陌生人操作熔炉、拾取部署物和授权别人的工具柜。实体主人、原生队友和管理员仍可访问。未引入 Friends 插件。
- Zone Manager 已加载，当前区域列表为空。没有坐标、范围和区域用途前不创建区域，也不设置 TruePVE 区域映射。
- Admin Logger 写本地 `adminlog` 日志并同步到服务器控制台；Discord 输出关闭、webhook 为空、排除列表为空。
- Remover Tool 只向 `default` 组授予 `removertool.normal`。`admin`、`all`、`structure`、`external`、`target`、`override` 均未授予任何用户或组。普通拆除要求实体所有权，允许原生队友，Friends/Clans/建筑所有者附加插件/工具柜旁路均关闭。每次最多 60 秒、25 个实体，成功拆除后开始 60 秒冷却。非空容器不能拆除；不收费、不退款，避免材料套利。
- Better Chat 只显示一个称号：普通玩家为 `[玩家]`，管理员和版主为 `[管理员]`。当前没有第二个聊天接管插件。

## 主要文件

- `server/public/cfg/server.cfg`
- `carbon/plugins/{TruePVE,PreventLooting,ZoneManager,AdminLogger,RemoverTool,BetterChat}.cs`
- `carbon/configs/{TruePVE,PreventLooting,ZoneManager,AdminLogger,RemoverTool,BetterChat}.json`
- `carbon/data/BetterChat.json`
- `carbon/data/ZoneManager/zone_data.json`
- `carbon/data/oxide.groups.data`

## 验证记录

- Carbon `c.plugins`：六个插件均为 loaded，failed plugins 为 0；既有 LocalLab 仍为 loaded。
- 六个配置文件均可被 JSON 解析；重载后自定义值仍保留。
- 运行时 `server.pve` 返回 `False`；持久配置也为 false。
- `c.show group default` 显示且仅显示 `removertool.normal`；六个高风险 Remover Tool 权限均为 0 users / 0 groups。执行一次 `server.save` 后授权已写入 `carbon/data/oxide.groups.data`。
- `zone_list` 返回 `None...`，确认没有擅自创建区域。
- `chat group list` 返回 `default, admin, moderator`。
- Carbon 核心日志未出现六个插件的编译错误、加载失败或运行异常。

尚需在游戏内由两个普通账号完成行为验收：玩家互伤、建筑伤害、队友与陌生人的容器/尸体/背包访问、实体所有权拆除、管理员命令日志落盘、聊天单次输出。服务器当前没有在线玩家，不能把这些交互项标为已实测。

## 常用维护命令

以下命令在服务器控制台/RCON 中执行：

```text
c.plugins
c.reload TruePVE
c.reload PreventLooting
c.reload ZoneManager
c.reload AdminLogger
c.reload RemoverTool
c.reload BetterChat
c.show group default
c.show perm removertool.normal
zone_list
tpve.usage
chat group list
```

创建 Zone Manager 区域前，至少先确定中心坐标、形状/半径、区域用途、进出提示、所需 flags，以及该区域应继续使用默认 PVE、使用独立 TruePVE 规则集还是排除 TruePVE。区域建好后再添加对应 TruePVE mapping。

## 2026-10-03 铁路多余车厢清理规则（最新）

服主追加确认允许玩家使用任何武器伤害车厢，已改为TruePVE的rail_wagons实体组及players can hurt rail_wagons规则，撤下TrainRocketDamage。普通车厢按原版伤害和死亡流程处理，车头保持原规则，装甲活动列车继续由活动插件保护；普通玩家挂接使用的车厢也可以被其他玩家攻击。玩家互伤、建筑及其他车辆规则未扩大。配置合并片段在config-templates/pve-essentials/TruePVE.train-wagons.patch.json，切换及实机验收边界见[车厢清理记录](train-rocket-damage-2026-10-03.md)。

## NPC尸体火焰清理（2026-10-04）

服主确认允许燃烧瓶烧毁NPC尸体、按原生流程变成包，亦适用于油井活动的固定队员。TruePVE默认规则集新增npc_corpses实体组（仅NPCPlayerCorpse）及fire can hurt npc_corpses规则，合并片段见config-templates/pve-essentials/TruePVE.npc-corpse-fire.patch.json。原规则anything can hurt dispensers已经覆盖NPC尸体，玩家署名的火焰亦按该规则放行；新增规则用于明确这一许可，不据此声称修复了所有火焰表现。实体组按实际类型精确匹配，不把玩家尸体纳入新增组。

活动尸体原先另被OilRigWaves的CanEntityTakeDamage及OnEntityTakeDamage阻止，无法仅用TruePVE规则覆盖。0.2.5只允许活动区内有效固定成员的纯Heat伤害清理本场NPC尸体；奖励箱、包、旁观玩家和活动外来源仍按原保护处理。伤害量、燃烧瓶成本与战利品沿用原版，不新增物品或抽奖；包继承活动归属和原有尸体清理/恢复生命周期。此变更属于便利减负及活动保护边界调整，提高集中搜刮效率，不改变每具尸体产出。详见[开发与部署记录](oil-rig-waves-development-2026-09-26.md)。
