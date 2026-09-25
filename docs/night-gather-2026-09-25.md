# 日夜手动采集倍率

状态：2026-09-25 服主确认规则；已部署并完成 Carbon 编译加载与状态检查，游戏内验收待做。

玩家问题：希望把有限在线时间更多用于 PVE 活动，减少重复砍树挖矿。此项属于资源经济与便利减负变更，暂不调整商店价格；经济由专项工作另行处理。

## 已确认规则

- 白天原倍；夜晚手动砍树、挖矿和手捡小资源时，`wood`、`stones`、`metal.ore`、`sulfur.ore` 为 2 倍。矿点／树木采完时的对应资源奖励同样为 2 倍。
- 采石场、巨型挖掘机、其他机器、作物、动物、箱子、NPC、活动奖励、货币和经验均保持原倍。高金矿 `hq.metal.ore` 不在白名单。
- 按游戏世界 `TOD_Sky.IsNight` 判断，不按真实时间或个人客户端亮度判断。NightVote 投票通过会在日落切到次日早晨，该次跳夜自然没有夜间采集时段。
- 全部玩家同规则、无额外权限；倍率和物品白名单可在配置中修改。Carbon GatherManager 维持关闭，避免同一采集产出由两套系统乘算。

## 实现与验收

自研 `src/plugins/NightGather.cs` 只修改玩家直接获得的物品数量：资源采集、矿点／树木采完奖励、手捡小资源。使用 Oxide 的 `OnDispenserGather`、`OnDispenserBonus`、`OnCollectiblePickedup` 钩子；不订阅采石场、巨挖或作物钩子。配置示例在 `config-templates/night-gather/NightGather.json`，真实配置保留在运行目录。`nightgather.status` 供 RCON／管理员检查当前昼夜及生效清单。

技术检查须确认插件能编译加载、白名单恰为四种、GatherManager 仍关闭。游戏内需用普通玩家身份分别在白天和夜晚测试树、普通矿点、矿点采完奖励和地面小资源，并核对高金、作物、采石场、巨挖维持原倍；再检查跳夜后的首个采集动作立即恢复原倍。重载插件和背包接近满格时也要核对，不以加载成功代替验收。

部署记录：部署前不存在同名运行插件或配置；当前 `carbon/modules/GatherManager/config.json` 为 `Enabled=false`。源码和配置示例分别复制到 `carbon/plugins/NightGather.cs` 与 `carbon/configs/NightGather.json`，部署后逐字节对比一致。Carbon 日志显示加载 Night Gather v0.1.0；RCON `nightgather.status` 回报 `enabled=True night=False multiplier=2 items=wood,stones,metal.ore,sulfur.ore`。检查时为白天，尚未实测夜间采集数量。
