# 流星雨完整首版配置

源码 [MeteorShower.cs](../../src/plugins/MeteorShower.cs)，玩法规则见 [世界与公共活动](../../docs/systems/world-events.md)。模板默认 `Enabled=false`、`Automatic=false`；运行配置单独维护在 `carbon/configs/MeteorShower.json`。

`EnableRewards=true` 使用正式物品和现有奖池，玩家自备 C4；`EnableDepletion=true` 保留有限库存。自动活动要求两项同时开启。夜采倍率不叠加。原型 `MeteorShowerPrototype` 与查看工具 `MeteorShowerTestView` 应先卸载，避免两套命令/生命周期并存；历史源码、已发物品与原型审计保留。

## 主要参数

- 三档宽度固定 10/20/30 米；`C4Counts` 按此顺序默认 5/10/15，大档不得少于 15。`ResourceBudgets` 的三项同序，矿种为 `stone`、`metal`、`sulfur`、`hqm`；高金发 `hq.metal.ore`。
- 2026-10-20原矿减半试行：石头/硫磺10万/20万/30万，金属67500/135000/200000，高金1250/2500/3750；只改 `ResourceBudgets`，`MedicinePowder.Budgets`、箱子、C4数量与时长保持。新矿创建时读取配表，更新运行配置后重载生效；重载会按既有规则清理旧矿并处理待退C4，已发物资不追扣。
- 默认 7～10 颗、一大两中其余小档；大档密码箱、两块中档精英箱。默认四矿种各至少一颗，其余按权重抽取。数量允许 4～32 且不超过 `MaxActiveNodes`。
- 90～120 分钟间隔从上一波最后一颗落地/取消时开始；预告提前 300 秒，各颗相隔 3 秒起飞。出生点在落点上方 250 米、水平偏移 300 米，8 秒斜向落地。这些飞行参数是首版实施值，视觉明天验收。
- 建筑/部署物外缘至少 100 米；巨矿不得侵入原生禁建碰撞体（`Prevent_Building`，含触发器），遗迹不再额外留 200 米。道路/铁路外缘额外 15 米，矿体间额外 30 米。`AvoidNaturalResources=false` 不避天然矿/树，`AllowRivers=true` 允许河流与河岸，包括低于海平面的内陆河床；海洋/近海、非河流水域、崎岖地形、已有活动区域、落地玩家/睡眠玩家/车辆仍检查。安全检查不因搜不到点而放松。
- 每秒最多 64 次候选检查，整波最多 12,000 次；失败保留旧矿，自动模式在 10 分钟后再次预告尝试。矿石仅在下一波全部落点及路径复查通过、第一颗起飞前清理。箱子独立保留出现后 15 分钟，取空提前清理。
- `TestLifetimeMinutes` 只限制手动单矿和无奖励视觉预览，正式矿体不使用此期限。`EnableWearStages` 默认 `false`，矿体落地后保持满态碰撞模型直至采尽碎裂，避免放大矿石跨阶段换模时把贴脸采矿的玩家卡进网格内（设为 `true` 可恢复原版阶段缩模）。普通铁镐目标 90/240 秒，电镐效率 2 倍，石镐 0.75 倍、回收镐 1.25 倍；实际操作时长待校准。

`Points=[]` 使用上述默认组合。非空数组完全替换默认组合，每点可写 `Mineral`（省略则随机分配）、`Width`、`ContainsCrate`；可选 `X` 与 `Z` 必须同时指定，省略则安全随机选点。例如点项 `{"Mineral":"hqm","Width":30,"ContainsCrate":true}`。至少 4 点；显式覆盖矿种可能改变四类保底，配置者须保证所需组合。固定点不安全时整波推迟。小档若主动配箱则为精英箱；大档为密码箱。

## 管理员/服务端控制台

| 命令 | 行为 |
| --- | --- |
| `meteor.status` / `meteor.status details` | 查看调度、矿体、箱子和故障摘要；详细位置仅管理员可见 |
| `meteor.start` | 正式预告，开始安全选点，5 分钟后整波坠落 |
| `meteor.start now` | 管理员验收用：略过预告等待，仍完整选点和复查，正式消耗/产出 |
| `meteor.preview` | 自动关闭且无现存矿时，整波无奖励坠落预览。矿镐不能采，贴上的 C4 会被移除，预览模式不返还实物 |
| `meteor.auto on` / `meteor.auto off` | 开关自动刷新，持久化设置；关闭不清理当前矿 |
| `meteor.markers on` / `meteor.markers off` | 运行中开关地图标记并保存配置，只增删自身标记，不清矿、不改库存 |
| `meteor.stop` | 关闭自动、清理本插件矿体/飞行，返还已记录待爆 C4；已经挣到的箱子保留原期限 |
| `meteor.audit` | 查看未决物品结算/箱子记录，无玩家账户输出 |
| `meteor.audit acknowledge <ID>` | 管理员核对实际物品后确认一笔未决记录；不补发，随后重载恢复服务 |
| `meteor.audit retrycrate <ID> unissued` | 仅核实从未发出的 Review 箱子可重试；已有箱子时拒绝 |

单矿诊断命令迁移为 `meteor.node.*`：`spawn`、`testnear`、`testpoint`、`status`、`list`、`inspect`、`stage`、`clear`。`stage` 仅改视觉阶段、不改资源库存。`clear all` 是明确的诊断清理，会连本插件奖励箱一起清理；通常停止活动使用 `meteor.stop`，保留已赚箱子。

## 中断与数据

运行数据在 `carbon/data/MeteorShower/`，包含真实玩家归属信息，禁止纳入 Git。结算与事件日志分别先临时写入并 `Flush(true)`，再原子替换；读写失败关闭产出，损坏原文件保留。资源物品操作与磁盘日志不是一个事务：发物品期间硬崩溃仍可能留下不确定记录，必须核对，不能自动再发一次。

正常重载取消矿石和飞行，返还明确未消费 C4；沿用仍存在的奖励箱及原期限，不重填。重启取消上一波未采矿量，不重新造已支付库存；只补明确未消费 C4 的返还。未出现的箱子先记待发，BetterLoot 尚未就绪时稍后重试；可能出现过的箱子进入 Review，禁止自动复制。未打开箱子在硬重启后不存在时也保留 Review；已打开箱子不重发。新存档归档旧审计，不把旧存档 C4 返还带入新经济。这是首版恢复取舍，详见交付记录及待验项。

## 当前维护状态

2026-10-04 已部署 1.0.3，i18n 与可配置中/大档标记已生效，自动刷新保持开启。此前 1.0.1 源码、模板及运行配置已采用服主最新选点规则，10:33 经服主授权重载，旧波清理，新正式波 7 颗全部落地。`MonumentGap` 已删除；运行 `AvoidNaturalResources=false`、`AllowRivers=true`、`Automatic=true`（服主随后要求开启）、`Points=[]`。首波 130 次候选找齐 7 点，约 2.8 秒进入坠落；尚未专门验收河流落矿、禁建边界几何、客户端可见性或多波性能。

可选本服管理员辅助插件 `MeteorShowerAdminView` 只提供服务端命令：`meteor.admin.teleport [矿编号]` 在唯一在线活玩家时传送至已落地正式矿旁安全位置；`meteor.admin.top [矿编号]` 直接传至矿体最高碰撞范围上方 0.5 米，默认最大正式矿，不做站位/碰撞检查（管理员自行使用 noclip/无敌）；多人时可定位唯一在线管理员，目标不明确则拒绝；`meteor.admin.network` 只读查看矿的同步状态；`meteor.admin.resync <矿编号>` 重建客户端副本并改为落地静态同步，不增减矿量、物资或箱子。均不提供玩家权限或免费消耗品。

## 提示语与语言

主插件支持中英俄三语的富裕部主题提示（`zh`、`zh-CN`、`en`、`ru`）。提示相关配置集中在 `Notifications`。

- `EnableProgressHud` / `HudHoldSeconds` / `HudMinRefreshSeconds` / `HudAnchorMin` / `HudAnchorMax`：控制挖矿与 C4 交互时的临时进度 CUI（显示可采比例、C4 锁定占比与本次累计产出，停手自动消失）。
- `EnableInventoryBanners`：向客户端发送原生 `note.inv` 右下角物品获得横幅（覆盖原矿、矿物粉末自定义名与退回 C4）。
- `C4AttachMergeSeconds` / `C4BlastMergeSeconds`：防抖合并连续贴附与引爆 C4 的聊天提示，原矿与矿物粉末合并为单条结算，彻底避免刷屏。
- `NoticeCooldownSeconds` / `BagFullNoticeCooldownSeconds` / `CompletionNotifyRadius` / `BroadcastPostponed`：控制错工具、配额已满、满包掉脚下、采尽出公箱提醒与选点推迟广播开关；全服落地广播在整波全部落地后统一触发。
- 更新文案后如需让旧运行环境生效，重载前请同步更新或清理 `carbon/lang/*/MeteorShower.json`（不纳入 Git）。

## 流星矿地图标记

`MapMarkers` 是新增配置对象：

```json
"MapMarkers": {
  "Enabled": true,
  "ShowSmall": false,
  "ShowMedium": true,
  "ShowLarge": true,
  "Radius": 0.18,
  "Alpha": 0.65,
  "LabelLanguage": "trilingual"
}
```

总开关关闭时各档均不标记；三档开关分别对应 10/20/30 米，默认中档蓝色、大档橙色。名称与小圆圈只在正式矿落地后显示，带矿种和宽度；手动诊断矿、无奖励预览和飞行阶段不显示，不提前泄露未落地坐标。标记为公共原生地图实体，不是售货机商品或玩家传送权限，不改变奖池、产量和 C4 成本。

`Radius` 是原生地图标记单位而非矿体米数，范围 `(0,2]`；`Alpha` 为 `[0,1]`。地图标记由所有玩家共享。`LabelLanguage` 默认 `trilingual`，用 `TierSmall`/`TierMedium`/`TierLarge` 与矿种键组合中英俄名称，宽度只显示一次。旧配置的 `bilingual` 仍显示中英双语，需手动改为 `trilingual` 才会增显俄语。也可指定 `ru`、`en`、`zh` 或 `zh-CN`；单语或中英模式沿用 `MapSmall`/`MapMedium`/`MapLarge` 与矿种键。俄语地图和 HUD 中的 `м` 表示矿体宽度（米），广播倒计时用 `мин`（分钟）。

采尽、外部销毁、停止活动、换波或重载均移除该矿的圆圈/名称，其他活动标记不动；箱子出现后不保留矿标记，也不启用箱子的原生位置标记。每个标记不存档；缺失时由现有 5 秒检查恢复，生成失败 10 秒后重试、警告节流，保留可采矿和库存。默认一波 3 个点共 6 个实体；状态显示 `markers` 总数，详细矿报告包含 `mapMarkers` 与 `mapLabel`。

运行中关闭/开启总开关可用 `meteor.markers off|on`，无须重载矿；其他设置修改运行配置后于维护窗口重载。模板默认活动与自动刷新关闭，运行环境是否开启以状态为准。

## 制药粉末配置

MeteorShower 1.0.4 与 ZaoPills 0.3.3 联动。`MedicinePowder.Enabled` 总开关；`Budgets` 的 `stone/metal/sulfur/hqm` 各有3个整数，对应10/20/30米完整矿体粉末总量。例：`"stone": [40, 80, 120]`、`"hqm": [80, 160, 240]`；金属和硫磺独立配置，示例为40/80/120。数值范围0～100000，0禁用单档产出；启用时必须包含四矿种及完整三档数组，未知矿种/缺档/负数拒绝加载，不覆盖配置。示例启用联动，但整个活动仍默认关闭；老配置不含此对象时联动关闭、配表为空，源码没有产量兜底。修改配表后重载生效，新矿创建时固定本矿总量。

按实际原矿交付比例、累计进度取整发粉末，完整采完精确补齐总量；多人取整边界不足1份归属差异随本次采集结算。工具效率/C4数量/原矿预算可独立修改，不按每击或每次爆炸写死粉末奖励。满包、死亡、离线沿用原矿公开掉落规则。ZaoPills提供 `ZaoPills_GetMeteorPowderStackLimit` 与 `ZaoPills_CreateMeteorPowder(amount)`，只创建真实矿物粉末、单次不超过其自定义堆叠，不暴露通用成品药创建或玩家免费领取命令。

`meteor.status` 显示 `powderEnabled/powderReady/pendingPowder`，详细矿体显示 `powderTotal`。来源插件暂不可用时，有粉末预算的矿暂停采集，待爆C4返还；恢复后可继续。已经结算的粉末明确交付失败，原矿回执保留粉末应发/已发量，每5秒最多处理8笔余量；交付结果不确定或磁盘写入失败关闭发奖，`meteor.audit`列出粉末状态。`acknowledge`只记录管理员核对结果、不补发；重载后解除活矿隔离。旧1.0.3不识别粉末回执，开始正式产出后禁止直接降级覆盖结算数据，应先核清待发/未决药材。

## 2026-10-22 固定点地图身份（1.1.2）

默认 `Points=[]` 继续使用当前地图安全选点。若为 Points 指定绝对 X/Z，必须同时填写 `FixedPointSeed`、`FixedPointSize` 和当前档 `FixedPointWipe`，三者匹配才使用固定坐标。未知身份或换图/同种子新档后，只保留该点的矿种、尺寸及箱型组合，坐标交给当前地图安全选点流程；会输出管理员警告，不把旧绝对坐标挪到新地图。没有新增游戏实体类别或奖励。
