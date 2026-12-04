# 2026年12月4日纪念碑阻塞物伤害修复

玩家反馈资源点红卡房门口的新版阻塞物无法被爆炸物破坏。本次为基础 PVE 保护兼容与原生探索成本恢复，保留原生破障抗性及成本，不调整奖励、采集倍率、玩家互伤或建筑规则。

## 原因与变更

服务器实际存在 monumentblocker_terminals、lockers、barricades、desks、trolley、ventcage 等实体。当前原生类型为 `MonumentBlocker : StagedResourceEntity`，继承 ResourceEntity；Carbon 有专用 MonumentBlocker 伤害钩子。TruePVE2.4.4 的实体组按具体类型名或 prefab 短名精确匹配，现有资源组未包含 MonumentBlocker，旧 Barricade 组也不匹配。ResourceEntity 伤害重载执行规则时落入 defaultAllowDamage=false，阻塞物伤害被取消。

只向真实配置 resources.members 追加 MonumentBlocker，沿用现有 `anything can hurt resources`，其余 JSON 逐项比较完全一致。原配置与运行源码备份到忽略目录 `backups/monument-blockers-20261204-233910/`；配置通过临时文件原子替换。

普通重载 TruePVE 会触发油井、车队、列车等插件的依赖卸载处理，可能结束当前活动。本次使用一次性仅服务器控制台维护命令，读取当前插件实例，只更新既有 EntityGroup.members 属性并清空既有 groupCache；没有重载 TruePVE、修改生产源码、添加 Harmony 补丁或调用游戏伤害方法。修改持久化在配置文件，下次正常启动/重载继续有效。

## 验证与边界

临时维护源码先经真实 Rust/Carbon DLL 编译，随后在主线程管理命令中执行当前 TruePVE 的生产 `EvaluateRules` 及 ResourceEntity `OnEntityTakeDamage`。使用当前世界实际存活的 MonumentBlocker 和在线玩家；不记录玩家身份，不实际执行 OnAttacked、引爆、扣血或生成奖励。

- 修复前：规则 Block，ResourceEntity 伤害钩子返回拦截结果。
- 修复后：规则 Allow，同一伤害钩子不再拦截。
- 玩家互伤对照 Block，普通墙体 prefab 规则对照 Block。
- 现有 default 规则集仍为活动规则集；配置与备份的唯一语义差异为新增成员。
- 临时 MaintenanceMonumentBlockers 已卸载并删除运行源码，证据和源码仅留在忽略备份目录。未遗留常驻诊断插件。

本次只让既有规则识别一个类型，既有 O(1) 实体组缓存机制保持；管理命令一次清缓存，无新增热路径钩子、全服实体扫描、持久化循环或每次伤害反射。实际玩家爆炸破障与原生抗性仍待游戏内反馈，以上检查不代替实爆验收。
