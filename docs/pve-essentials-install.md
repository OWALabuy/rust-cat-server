# PVE 日常基础第二批安装

2026-10-09更新：服主确认分解机改为商店获取，材料合成已关闭；购买800、满耐久手动回收160猫币，已有机器和主人/队友锤击收回规则保留。以下制作配方与额度为历史安装基线，当前流程见[上架记录](recycler-shop-deployment-2026-10-09.md)。

> 这是 2026-09-22 的安装快照。Server Info 页面和欢迎语已于 2026-09-23 更新；当前状态见 [服务器介绍运维记录](server-info-2026-09-23.md)。

日期：2026-09-22。服主授权安装并配置目前必要的 PVE 基础功能，并明确分解机可由放置者或队友锤击回收。通过现有服务器热加载完成，没有重启或清档。

## 已部署

| 插件 | 版本 | 来源 | 当前作用 |
| --- | --- | --- | --- |
| Extended Recycler | 1.2.8，本地适配 | [uMod，MIT](https://umod.org/plugins/extended-recycler) | 可制作、放置，主人/原生队友锤击回收 |
| NTeleportation | 1.9.6，官方原文件 | [uMod](https://umod.org/plugins/nteleportation) | 普通玩家设家/回家；标点能力保留独立权限 |
| Restore Upon Death | 0.6.5，官方原文件 | [uMod](https://umod.org/plugins/restore-upon-death) | 主背包、快捷栏、穿戴死亡后恢复 |
| Farm Tools | 1.2.3，本地适配 | [uMod，MIT](https://umod.org/plugins/farm-tools) | 手动批量种植、收获、取克隆、查看基因 |
| Server Info | 0.5.9，官方原文件 | [uMod](https://umod.org/plugins/server-info) | `/info` 中英说明与命令介绍 |

安装源码哈希见 [当前文件清单](../manifests/plugins.local.json)。两份本地适配源码及声明在 `src/third-party/extended-recycler/` 和 `src/third-party/farm-tools/`。其余保留官方源码，不将所有第三方插件纳入源码仓库。

## 配置与玩家操作

以下是这次安装采用的可调整测试配置，不代表最终经济和成长数值。

### 分解机

- `/recycler.craft`：每台消耗废料 500、金属碎片 5000、高金 50、齿轮 10，沿用官方材料配方。
- 每人初始制作额度 2 次；这是累计制作额度，不是同时放置上限。`/recycler.balance` 查询剩余。
- 制作获得带特殊皮肤的修理台物品，放置后转换成分解机；不额外改变分解速度或收益率。
- 普通锤子敲击回收；**放置者或回收者所在原生队伍包含放置者**才允许，且回收者必须有当前建造权限。离队后不再享有队友回收资格。
- 官方的 `Only owner can pickup` 保持 true，并添加本地 `Allow owner teammates to pickup=true`；不能单纯设前者为 false，否则会放宽到其他有建造权限的人。
- 回收再放置不消耗制作额度。保留上游近期受伤 30 秒检查。
- 回收前应先取走机器内物品；上游回收流程会把剩余内容物掉落到地上。非空/满背包的实际拾取结果仍需游戏内验收。
- 地基消失仍按上游流程销毁并返还分解机物品；未启用上游自定义伤害降低逻辑。只处理对应插件皮肤的个人机器，不允许回收地图原生公共分解机。

### 回家与标点

- `/sethome 名称`、`/home 名称`、`/listhomes`、`/removehome 名称`；名称建议使用英文字母和数字。
- 每人 2 个家，回家等待 5 秒、冷却 300 秒、不收费、不设每日次数上限。
- 需要工具柜与合法地基，允许自己/原生队友建筑；Friends、Clans 集成关闭。
- 暂不开放 TPR、城镇/据点传送、船上设家或 TPB 返回；未自动传送在线或离线玩家。
- 标点权限 `nteleportation.tpmarker` 已注册，未向任何组/用户授予。服主此前要求独立权限，但尚未指定获得资格的群体。
- 已开启 ZoneManager 普通传送检查及 RaidableBases 标点目标区域检查。**当前标点入口直接调用玩家传送，不经过 `CanTeleport`；不能声称地下城禁传送已完成。** 地下城专项需要独立适配该路径。

### 死亡保物

- `restoreupondeath.default` 三栏损失均为 0；手持物、原版可穿戴背包不主动掉落。
- 不因自杀取消保物；复活不额外叠加默认石头/火把。
- 既有 Backpacks 已设置不掉落、不擦除，本轮未改其容量或其他配置。
- 恢复记录保留期配置为 3650 天，避免沿用上游 7 天过期后丢掉待恢复物品；新地图清档时清除恢复记录，避免带入旧地图。长期成长继承仍另行设计。
- 原插件在死亡时记录、复活时还原，不等于永远不产生尸体，也不保证各种自定义物品已验收。经验系统尚未上线，**本轮没有实现死亡扣经验**。
- 源码已确认 `OnRestoreUponDeath(BasePlayer)` 或 `isEventPlayer` 返回非 null 可阻止其处理；供未来地下城集成使用。接口存在不代表未来物品来源规则已经实现。

### 种植工具与说明页

- `/harvestall`、`/plantall`、`/cloneall`、`/clone`、`/genes`，`/farmtools` 查看帮助。操作范围沿用上游 4 米。
- 本地增加主人/原生队友和建造权限检查，覆盖目标盆、单株取克隆与箱内基因查看，防止直接命令绕过本服所有权边界。
- 批量种植只接受手持 `seed.`/`clone.` 物品，并补齐部署组件和种植插槽空值检查。
- 这是手动批量减负，不是 F10 持续自动光环。`harvestall` 沿用上游行为，会清理枯萎作物；克隆与收获是不同命令。
- `/info` 提供入门、命令、种植和分解机四页，中英并列；关闭首次登录强制弹窗与常驻按钮，玩家主动打开。
- ServerInfo 是介绍面板，不是完整可点击命令入口或活动 HUD；不能把 F01 全项标为完成。
- ExtendedRecycler 与 FarmTools 全部消息提供 `zh`/`zh-CN`，英语保留；NTeleportation 翻译 93 个回家和公共错误提示，其他管理/未开放功能回退上游英语。全服国际化仍未完成。

## 权限与备份

本次只向 `default` 新增：

```text
extendedrecycler.use
nteleportation.home
restoreupondeath.default
farmtools.clone
farmtools.clone.all
farmtools.harvest.all
farmtools.plant.all
farmtools.genes
```

未发放 unlimited、VIP、传送管理员或标点权限。既有 QuickSort、经济、Backpacks、基地等权限与配置没有在本轮调整。

安装素材、原下载和安装前权限数据位于忽略目录 `backups/pve-essentials-20260922/`。可复用配置入口在 [配置样例目录](../config-templates/pve-essentials/README.md)，没有玩家数据或凭据。配置样例的缺失字段由对应版本插件填入默认值。

回滚应先撤销上列新增权限并逐个卸载新插件，再将新源码移出热加载目录；保留新产生的待恢复库存和分解机数据。**不要直接整体覆盖权限备份**，其他任务或玩家可能在安装后已有新更改。已有个人机器存在后卸载 ExtendedRecycler 会失去其行为，回滚前先处理机器。死亡保物卸载前确认是否存在尚未恢复的记录。

## 验证与尚未验收

- Carbon 当前 21 个脚本 loaded，0 failed、0 unloaded；五个新增插件编译加载成功，最终快照无 hook exceptions。
- 配置重载后：分解机主人/队友开关、回家 2/300/5/无限次、死亡三栏零损失保留；JSON 可解析。
- 运行时核对 default 的分解机、回家、保物和种植授权；标点和 unlimited 均为 0 users/0 groups。执行 `server.save` 保存。
- 本地适配源码与运行端 SHA-256 一致；安装前已有 16 个插件源码哈希全部未变。
- 安装时段日志未发现新增错误。ExtendedRecycler 初始化扫描世界有一次约 2.4 秒慢钩子告警，随后重载约 0.3～0.4 秒；不能将这次结果泛化成所有负载下都无性能问题。
- 本次未操作在线玩家库存、强制死亡或传送玩家。**仍需普通账号游戏内验收**：主人/队友/陌生人各敲一次分解机，退出队伍后重试；制作材料与额度扣除、回收再放置、非空机器与背包满；合法设家与回家；死亡后装备、附件、克隆基因和背包内容；种植盆权限与产物守恒；中英页面显示。
