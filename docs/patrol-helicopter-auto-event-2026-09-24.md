# 原版武直自动事件关闭记录

日期：2026-09-24。服主要求停止原版巡逻武直自动来袭；以后希望由玩家主动召唤不同难度的武直，并分别获得奖励。后者目前是玩法方向，难度、召唤成本、战斗区域、奖励与归属尚未策划或实施。

## 本次变更

- 服务器 `print_server_events` 原显示 `patrol_heli` 启用，间隔为 36–54 小时；空投、军用运输直升机、货船等是独立事件。
- 控制台执行 `events.set_event_enabled patrol_heli false`，随后 `print_server_events` 显示 `patrol_heli enabled: False`，其他事件仍为 `True`。
- 同一命令写入运行端 `server/public/cfg/server.cfg`，供下次启动加载。该运行配置按仓库规则忽略，不纳入 Git。修改前副本在忽略目录 `backups/patrol-heli-20260924/`。
- 此命令只阻止该事件**后续自动触发**。已在世界中的武直不会因此自动消失；管理员主动调用或未来插件召唤武直是否仍可用，需在安全测试时验证。

## 后续玩家召唤活动边界

玩家自选难度再召唤，不能把原版随机骚扰改成另一个会攻击邻居或炸家的来源。活动实施前需要确定召唤地点/战斗范围、建筑与旁观者保护、参加资格、召唤成本、失败和中断处理、奖励归属及防止重复结算。当前 `TruePVE` 默认规则未设置 `NoHeliDamageBuildings` 标志，因此不能仅因服务器是 PVE 就推断武直无法损坏玩家建筑。召唤活动上线前按普通玩家身份做建筑伤害与火箭/燃烧弹验证。

## 复核与恢复

- 当前运行状态：控制台 `print_server_events`，应显示 `patrol_heli enabled: False`。
- 重启后复核同一输出，确认 `server.cfg` 在启动时生效；本次没有为验证而重启服务器。
- 如需恢复自动事件，删除 `server.cfg` 中的 `events.set_event_enabled patrol_heli false`，运行 `events.set_event_enabled patrol_heli true` 并复核。

参考：[Facepunch 服务器配置说明](https://wiki.facepunch.com/rust/Creating-a-server)；本服控制台 `find set_event_enabled` 明确说明禁用事件后不会自动触发，`print_server_events` 提供实时状态。
