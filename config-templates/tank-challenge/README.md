# TankChallenge 1.1.1 / TankChallengeLoot 1.0.1

完整四档召唤坦克挑战。2026-09-28 已部署，正式服已开启并接入 `/shop` 的「挑战补给」。本目录模板保留关闭默认值，避免新环境未经核验直接开放。

必须同时加载 `TankChallengeLoot`、TruePVE、PreventLooting、BetterLoot。`TankChallengeLoot` 独立保护剩余奖励；维护主插件时保留它运行。

| 难度 | 坦克血量 | 普通／重甲科学家 | 坦克箱 | 售价／回收价 |
| --- | ---: | --- | ---: | --- |
| 简单 | 1000 | 6／2 | 3 | 60／30 |
| 中等 | 2000 | 7／3 | 5 | 100／50 |
| 困难 | 3000 | 8／4 | 7 | 140／70 |
| 精英 | 4000 | 10／6 | 9 | 180／90 |

玩家购买对应坦克烟并投掷。运输机约 20 秒后抵达投放点，坦克挂四顶原生降落伞下降，稳定着地才开战；运输与下降期间无攻击、无受伤，不额外掉落普通空投箱或降落伞物品。平缓坡面可用，仍需满足安全落点及完整巡逻路线。每人每档独立冷却一小时，每人同时一场（含科学家阶段），默认全服四场。坦克箱与残骸立即灭火，领取名单固定为召唤时队伍；战斗资格按当前原生队伍判断。坦克建筑伤害只开放给当前队伍有 TC 授权的建筑块。

- `/tank`：帮助与各档冷却。
- `/tank refund`：领取离线或满包时保留的退烟。
- `/tank leave`：放弃自己的挑战，不退款。

科学家死亡后直接留下原生战利品背包；里面是原生死亡奖池，不能获得其战斗配装。已有本活动的隐藏尸体在保护插件加载后搬出原物品，领取名单保持原样。

额外烟掉落尚未启用。商店增量配置工具为 `tools/tank_shop_config.py`，默认只预览，`--apply` 才写运行配置并备份；不覆盖其他商品，不添加买卖额度。现有全量商店工具遇到新增目录项会要求复核，后续修改价格请沿用本增量工具。

## 管理与验收

服务端／管理员控制台：

- `tankchallenge.maintenance true|false`：暂停／恢复新烟投掷与商店购买入口，不中断已有活动；运行配置同步保存。
- `tankchallenge.status`：就绪、开放、活动数和待退烟数。
- `tankchallenge.test auto easy|medium|hard|elite`：远离玩家的隔离实例，无战斗伤害，无正式经济产出。
- `tankchallenge.test auto easy concurrent slope`：额外要求坡度至少 8° 的隔离空投落点；其余难度同样可用。
- `tankchallenge.test target`：对隔离科学家注入真实联网玩家目标，验证追击与归位状态；测试实例依然无伤害。
- `tankchallenge.test all`：测试实例位置、血量、转向、阻挡、重寻路、停滞时长与脱困状态。
- `tankchallenge.test kill`、`killnpc`、`bag`：分别走原生坦克死亡、单个科学家死亡、尸体转背包链。
- `tankchallenge.test status [easy|medium|hard|elite]`：箱数、科学家数量／配装／导航、尸体奖池与配装 UID 检查。
- `tankchallenge.test cleanupall`、`tankloot.test cleanup`：清理隔离测试敌人与测试奖励。
- `tankloot.test status`：独立战利品保护及测试奖励数量。
- `tankloot.test loot bag`：检查隔离背包的队伍领取与物品转移判定。
- `tankloot.test audit`：只读列出本活动尸体／背包物品身份与数量，用于排查漏物和重复迁移。
- `tankloot.test loot`：通过未联网测试对象核验真实领取／搬运判定函数，不冒充客户端搜刮操作。

原型 `/tanktest` 已由上述隔离测试命令取代，正式玩家只用 `/tank` 和商店烟。

战利品不由活动结束定时删除，使用原生寿命；不要删除战利品保护数据后再开放服务器。主插件重载中断运输、下降或坦克阶段时退烟并撤销对应档冷却，已开始坦克死亡结算不退款或重发奖励。正式流程和验证边界见 `docs/tank-challenge-development-2026-09-28.md`。
