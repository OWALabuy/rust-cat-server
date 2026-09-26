# 装甲列车首版配置模板

这是示例，不是运行配置。首次部署必须先完成 [开发与验收记录](../../docs/armored-train-event-development-2026-09-26.md) 的隔离服验证。自动刷新及甲板已验证标记默认均关闭。

车厢使用本地资产清单存在的 `trainwagona.entity.prefab` 空车候选，**具体甲板高度、可攀登位置和科学家射界尚未游戏确认**。上列 1.8 米高度为待校准值。禁止改成 TrainCarUnloadable 派生的矿物／燃料／货物车，插件会拒绝其额外原生资源。

管理员控制台：`armoredtrain.tracks` 只读查看地表来源与连通走廊诊断；`armoredtrain.status` 查看；`armoredtrain.start` 在甲板已验证后启动实际活动；`armoredtrain.stop` 结束。本插件未提供普通玩家特权命令。仅在隔离测试服，可用 `armoredtrain.start staging` 绕过甲板验证标记用于首次检查；它产生普通活动物资，不能当成正式服无经济影响的测试命令。

校准成功后设置 `DeckLayoutValidated=true`；完成全部普通玩家保护、交接、奖池和中断用例后才考虑 `AutomaticScheduling=true`。每类60–90分钟、提前5分钟预告、累计30分钟无人认领、离场5分钟、搜刮20分钟均为本次已确认规则，未开放随意改数值的入口。

维护卸载／热重载会撤离并清理自有活动箱、历史NPC尸体及其自然掉落包，未取物资消失；玩家合法已领取物品、玩家尸体和背包不删。正常结束保留原归属NPC尸体自然到期。禁止往活动容器存私人物品。
