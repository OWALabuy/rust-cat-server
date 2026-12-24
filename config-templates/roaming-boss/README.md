# 野外常驻近战首领（`RoamingBoss`）配置说明

`RoamingBoss.json` 对应运行目录 `carbon/configs/RoamingBoss.json`。

- **定位**：山地领地常驻纯近战人形首领「坤」（公鸡服 + 鸡窝帽 + 砍刀），`10,000` 血至死零回血，跨重载/重启保留残血与半血随从状态，清档自动重置。
- **伤害与归属**：仅吃近战与投掷冷兵器（枪械/弓弩/爆炸物/炮塔对本体无效，半血召唤的 2 名随从允许枪械与己方炮塔清理）；被动受有效攻击才开战并锁定当前队伍，全队离场或离线满 5 分钟释放残血。
- **掉落**：击杀在原地生成受 `EventCore` 保护 30 分钟的尸体背包（不掉箱子），必出 1 颗巨型蓝色药丸、神经催化剂 ×2、强韧心脏 ×2、1 把顶级军枪、C4/火箭弹/高金及概率困难/精英油井卡，同时发放队伍猫币与 `CatExperience` 经验。
- **管理命令**（控制台或 `roamingboss.admin`）：`boss.status`、`boss.spawn`、`boss.respawn`、`boss.spawnnear <玩家>`、`boss.kill`、`boss.reset`。
