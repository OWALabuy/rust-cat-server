# 吃枣药丸配表

这些文件是开发示例，不是已部署的运行配置。策划依据为[吃枣药丸策划](../../docs/design/35-zao-pills-design.md)。示例包含 24 种持续药效茶变体、单档亚硝酸钠和碎玻璃、4 档华子、猫爪采集器及对应配方，另有神经催化剂；所有名称与简介统一中文。

编辑 `tables/*.csv` 中的数值和文案，再生成 JSON；不要手动维护两套数据。`settings.json` 只放通用设置。所有 CSV 使用 UTF-8、英文稳定字段名；布尔填写 `0` / `1`，概率为 `0`～`1`。含逗号、引号或换行的文案使用标准 CSV 引号。皮肤 ID 必须按文本列保存完整十进制整数，不能让表格软件转成浮点数或科学计数法。

```sh
python3 tools/zao_pills_config.py validate
python3 tools/zao_pills_config.py export
python3 tools/zao_pills_config.py check
python3 tools/test-zao-pills-config.py
```

工具默认读取本目录，导出本目录的 `ZaoPills.json`。可用 `--directory` 指定另一套完整配表，用 `--output` 指定输出文件。安装资源在场时，工具还核验 `Bundles/items/*.json` 的原版短名及 `Bundles/AssetSceneManifest.json` 的完整 prefab；`--no-local-verification` 仅用于没有服务器安装资源的离线配表检查，不代表实体接入通过验收。输出整包先校验，再以同目录临时文件原子替换，失败保留上一份文件。工具拒绝向本仓库的 `carbon/` 运行目录直接导出。

## 物品身份与外观

模组物品用原版短名与稳定专用 `skin_id` 共同识别；显示名、文案、图标不参与身份判断。这里从 `9100000000000000001` 起分配的整数是本插件的本地身份命名空间，**不是 Workshop 皮肤、美术资源或外观已验证的声明**。已有编号不能因为改名、排序或改文案重新分配。原版蘑菇、金属碎片及高品质金属使用 `identity_kind=vanilla` 和 `skin_id=0`。

载体：植物药基用 Captain’s Log，粉末用 Coal，浓缩物、两种心脏及神经催化剂用 Blood，蓝藻用 Paper Map，原有成品药用基础抗辐射茶，华子用普通马蹄铁，猫爪采集器用战斗刀。模组材料与茶成品堆叠 2000，工具堆叠 1；未用华子堆叠 2000，已用华子每格 1 根。原版材料表中的堆叠是原版参照，不能借此改变原版物品或其他插件的堆叠规则。

`icon_key` 是稳定美术资产引用。[icons](icons/) 已包含 30 张专用透明 PNG，[资产清单](icons.manifest.json)记录映射、来源方式与哈希；它不是 `Item.iconImageId` 的 FileStorage CRC，也不是另一个物品身份。背包简介的原生附加标签尚需技术验证，CSV 简介已可供调制台及药效 UI 使用，不宣称直接替换原版详情底部简介。

2026-10-03：按服主批准的[风格总览](../../docs/design/assets/zao-pills/icon-study-v1.png)裁图，并使用内置 image_gen 补齐其余 14 张图标；[风格规范](../../docs/design/assets/zao-pills/icon-style-v1.json)及同目录提示词文件用于后续扩展。图片统一 512×512，主体居中，原版三种配料仍使用原图。运行目录为 Carbon 数据目录下的 `ZaoPills/icons/<icon_key>.png`。0.1.3 已接入背包、制作、药效和药品说明菜单；`zao.icons` 是管理员只读诊断，`zao.icons reload` 重新读取图标并刷新已有玩家物品，不发放或移动物品。

`python3 tools/prepare-zao-pills-icons.py` 检查覆盖、格式、透明度、安全边距与重复图片，并生成 64/128 像素预览，不部署。后续新增图标使用已完成单图作参考，逐张检查深浅底轮廓；文件校验不能代替视觉验收。服主已反馈游戏中存在毛边；初查发现总览裁图残留半透明灰底，粗制LSD进入单图去灰边对照，其他资产仍待逐项视觉确认。

## 表与工程扩展

每张 CSV 的首行即正式字段顺序，导出后同名数组放在 JSON 根节点；`messages.csv` 导出为键值对象，`settings.json` 导出为 `settings` 对象，`schema_version=1`。完整字段与类型校验见[生成工具](../../tools/zao_pills_config.py)。

在已确认表结构上增加以下工程字段，用来实现已批准的二级菜单和阻止未知绑定投放，不改变配方或产量：

| 表 | 扩展字段 | 用法 |
| --- | --- | --- |
| `items` | `description_key` | 引用每个品质独立的中文简介；原版原料可为空 |
| `items` | `menu_family` | 一级药种菜单；夜视、呼吸、小/中/大药丸各自独立。它不同于药效互斥的 `group_id` |
| `material_sources`、`organ_targets` | `enabled` | 实体绑定及行为接口未可靠核实时为 0，不能因表内列出就自动投放 |
| `loot_container_rules` | 整张新表 | `rule_id,target_prefab,location_kind,pool_id,chance,selection_mode,enabled` |
| `loot_pool_entries` | 整张新表 | `pool_id,entry_id,item_id,amount,weight` |
| `cardroom_bounds` | 整张新表 | `room_id,x,y,z,size_x,size_y,size_z,world_seed,world_size`；实际测量的卡房边界，可为空 |
| `smoking_profiles` | 可选新表 | `item_id,heal_per_puff,puffs_per_item,max_condition,puff_interval_seconds,dizziness_seconds`；华子专用多口使用，不进入一次消耗整颗茶的 `drugs` 表 |
| `pickup_reward_rules` | 可选新表 | `rule_id,target_prefab,pool_id,enabled`；天然红卡/蓝图碎片拾取后投放，奖池复用 `loot_pool_entries` 的最终数量与权重 |
| `durability_targets` | 可选新表 | `native_shortname,reduce_wear,allow_repair`；精确短名白名单，两项能力独立配置，未知短名默认不生效 |
| `respawn_profiles` | 可选新表 | `item_id,use_message_key,respawn_message_key`；单档亚硝酸钠和碎玻璃的一次死亡/复活配置，不进入持续药效 `drugs` 表 |

效果处理器白名单：`night_vision` 配 `green_daylight` 或 `daylight`；`underwater_breathing` 配 `free`；`max_health` 配 `total`；`durability` 配 `reduce_wear`；`durability_repair` 配 `current_max_fraction_per_5s`。耐久两种数值均为0..1比例（不含0），修复仅限至纯且要求减耗为1。粗制/标准夜视是个人白天加绿色自研滤镜，精制/至纯是个人白天；这不是原生夜视仪的实际开关，绿色表现需要实机验收。`numeric_value` 对生命药表示总生命上限，其余两个当前填 1，不解释成倍率。

简介为静态文案，没有占位符。药效摘要和提醒可用 `drug_name,quality_name,remaining_time,remaining_seconds`；生命结束确认另可用 `max_health_before,max_health_after,current_health,health_after_cancel`。模板不执行表达式、属性访问或格式字符串。药效 UI 的实际结算数据由插件提供，不能在文案里写死恢复 100 血。

## 来源绑定与启用范围

示例整体 `settings.enabled=false`，全部来源行也为 `enabled=0`。这是未部署的开发交付：本机资源存在验证与玩家行为验收分别记录，不能因为导出成功就向正式经济自动投放。后续在完成对应技术验证和部署授权后，在配置副本中启用适用行。

已用本机清单核对 10 个矿点 prefab（普通/沙地/雪地石、金属、硫及 HQM）、4 个散矿、普通动物尸体、2 个水下箱、37 个活体目标路径；整鱼使用 9 个真实 shortname。路径统一完整小写。牛/公牛与羊要求 `adult_only=1`，幼牛、羔羊、螃蟹和水母不进入活摘列表。公牛是成年牛的原生实体变体，共用已确认的成年牛规则；不能把幼体 prefab 换名当成成年目标。

`crop_biomes.crop_id` 使用原版收获物短名，因此大麻对应 `cloth`，其余对应玉米、土豆、南瓜、小麦、五色浆果与三种花的收获物短名。野生植物固定最低品质 2 个；玩家种植为 `2 + H`，品质才使用群落矩阵。这张表不额外为蘑菇提供药基。

动物尸体行使用尸体 prefab。战斗 NPC 尸体共用实体类型，因此 NPC 来源行使用原活体 prefab：实现必须通过已保存的死亡来源身份匹配；没有来源记录时不发奖励，不能只看到通用 NPC 尸体就判为普通科学家。常规战斗科学家给 2、重装给 4，商人、和平卫士、Boss 和活动 NPC 没有通用兜底奖励。

兔子、松鼠、青蛙、海龟尚未定位独立可刨尸体 prefab，其 `corpse.pending.*` 行保留已确认数量和原物种实体，禁用等待真实可刨尸体/来源追踪；不能把死亡或受击当成成功刨取。鸡圈鸡的活体单独列出，不凭不存在的专用尸体名称补造来源。

## 战利品规则

每个新自然容器只进行一次规则抽奖，开关箱、腾空、重载都不能重抽。`weighted_one` 中奖后从池中按权重取一项，`bundle` 中奖后一起添加池中全部条目；**不能把原料包拆成两次独立概率**。原版内容保留。额外条目整包放不下时整包跳过，并记录本次已处理；不挤掉原物品、不掉地或等玩家取走后补发。

| 规则 | 一次中奖概率 | 中奖结果 |
| --- | ---: | --- |
| 路边普通桶 1/2 | 0.02 | 一瓶粗制药：夜视 50、小药丸 30、呼吸 20 权重 |
| 路边普通板条箱 | 0.10 | 同一粗制池 |
| 卡房普通板条箱 | 0.50 | 浓缩物 2 + 粉末 4 |
| 军事箱 | 0.75 | 浓缩物 4 + 粉末 8 |
| 精英箱 | 1.00 | 浓缩物 8 + 粉末 16 |

`location_kind=road`、`cardroom`、`any` 是行为限定，不是根据外观判断。当前示例全部禁用；卡房普通箱必须有明确卡房位置判定或配置边界才能启用，不能把所有 monument 都认作卡房。`any` 仍只允许可靠确认的原版自然刷新，不能扩展管理员生成、自定义 Boss/活动或玩家容器。军事箱和精英箱的其他原生变体、海上桶等只在实际分类核实后补规则，未列出的 prefab 默认无额外奖励。红色油桶、武直箱、坦克箱没有普通粗制成品规则。蓝藻、心脏和高级药基不进入箱池。

`cardroom_bounds.csv` 目前只有表头，没有猜测当前地图的坐标。每行使用世界坐标中心 `x,y,z` 和轴对齐包围盒的完整尺寸 `size_x,size_y,size_z`，长度单位与游戏世界一致；中心可为负数，尺寸须为正有限数。`world_seed` 使用原生有符号 Int32，`world_size` 为正 Int32。插件必须先筛选匹配当前地图 Seed 与 Size 的边界，再检查箱子位置；边界为空或地图不匹配时不套卡房奖励。换图或清档后须重新测量，不能沿用另一个地图的旧边界。区域重叠不会增加抽奖次数，同一容器规则仍只抽一次。

与 BetterLoot 整合时必须确定唯一奖池投放方和刷新完成时序，避免两个插件各抽一次；本交付没有修改 BetterLoot 运行配置。巨型药丸没有配方，也不在普通箱池中；Boss 来源仍需后续具体绑定。

## 验证范围

测试覆盖已确认完整配方与时长、每种药的独立简介、精确 UInt64 身份、药基等级严格匹配、矿点配额、鱼种与蓝藻概率、一次抽奖的粗制池及原料整包语义、Boss 输出限制、交叉引用、模板场景、重复绑定、无效概率、CSV 转义、错误导出保留旧文件和确定性重新生成。它们不等于服药、视效、活摘、尸体钩子、客户端图标或插件重载的游戏内验收。

## 华子与催化剂：0.2.1

四档华子 ID 为 `huazi.q1` 至 `huazi.q4`，专用 skin 为 `9100000000000000031` 至 `9100000000000000034`；催化剂 ID 为 `neural_catalyst`，skin 为 `9100000000000000035`。当前这五种新增物品的 `icon_key` 为空，暂用原生载体图标，专用美术尚未制作；已有 30 张图标不因此替换。

华子放入快捷栏选中，按一次右键抽一口。成功立即回复 50/200/800/2500 生命，每根 8 口，满耐久 100，每口扣 12.5；满血、四秒间隔未到或模块未就绪时不扣次数。首次使用整叠烟会保留快捷栏中原 UID 的那一根，把剩余完整烟移到空格；没有可用空格则拒绝使用。半根烟显示剩余口数，不能合堆、拆分、修理或装备到动物身上。普通马蹄铁行为保持原样。四秒眩晕使用半透明遮罩和倒计时，服务器拒绝新的枪械/近战/投掷等已核对攻击 RPC，换枪不解除；实际右键上报、遮罩和攻击补丁安装仍需游戏内验收。

间隔与眩晕按玩家保存剩余在线秒数，普通重载和转交不补次数。免疫药尚未开发，本模块仅提供 `ZaoPills_SetSmokingImmunity(BasePlayer, bool)` 给后续插件内部集成；抵消眩晕不消除抽烟间隔。主动解除眩晕仍是待定玩法，首版未提供免费取消入口。存档读取或写入失败时华子使用关闭，不覆盖坏文件；制作/自动填料也会在华子模块未就绪时拒绝，不扣材料。

`smoking_profiles` 工程校验限定每根 1..10000 口、最大耐久不超过载体原生 100、每口耐久成本至少 0.01，保证原生浮点耐久可可靠表达；正式配置仍为每根 8 口。两张新增表保持 schema 1 下可选，完全不含新物品的旧配置缺新表仍有效；有华子物品时不得漏掉对应 profile。至纯配方仍需实际布单栈至少 5000，不能只把示例参考堆叠写大。

开发模板中的四个拾取规则和八个箱变体规则全部默认禁用。2026-10-04 按服主要求，运行配置已启用这十二条新规则；模板不作为运行配置镜像。地图刷新及拾取来源仍要求完整原生 SpawnPointInstance/已注册非临时 SpawnGroup/monument 关系；通过前置拾取钩子后仍须观察原生 `GiveItem` 成功，才独立抽一次。普通碎片保底 1（80% 为 1，20% 为 2）、红卡保底 1（50% 为 1，40% 为 2，10% 为 3）、高级碎片保底 2（50% 为 2，40% 为 3，10% 为 4）。同一实体两个碎片不乘奖励。新箱来源与原浓缩物/粉末独立，满箱整份跳过，锁箱解锁后交付。0.2.1 已接入原生武直/Bradley 死亡生成的精确箱子及本服正式武直/坦克挑战；其他活动和运输直升机事件箱不能只因同 prefab 就投放。部署不追补现存箱子，地图箱下次自然战利品生成、战斗箱下次正式掉落才开始抽奖。

战斗箱每箱独立 50% 概率追加 1 个，保留原奖品、容量和领取归属。正式武直在普通填奖后调用追加，坦克在 `FinishNative` 关闭物品输入前调用；ZaoPills 反查该精确箱子的活动 ID，测试战斗不投放。原版掉落通过原生 `OnDied` 前置/后置/最终清理的上下文捕获箱子，仅原方法正常完成后排队追加，死亡被取消或抛异常不投放。战斗箱按生命周期结算一次，重载、开箱和重复通知不重抽；封箱后不绕保护补发失败项。满箱仍整份跳过，不挤走原奖品或自动扩格；已创建物品 UID 缺失时保留待核记录。

催化剂抽奖结果和实际奖励 UID 独立持久化。交付失败重试同一物品，不重抽；已创建 UID 在重载后无法找到时保留记录供人工核对，不自动补发。正常重载恢复有逻辑测试；进程崩溃时 Rust 存档与 JSON 回执不能跨文件原子提交，不宣称完全解决断电恢复。服务器上的自然刷新关系与新投放尚未游戏内验收，已启用配置不等于每类实体实际发放通过。

技术检查使用本机 Rust/Carbon DLL 编译和实际成员提取测试；以下命令均不部署：

```sh
python3 tools/build-zao-pills.py --check
python3 tools/compile-zao-pills.py --boss-adapters
python3 tools/test-boss-catalyst-adapters.py
python3 tools/test-zao-pills-smoking.py
python3 tools/test-zao-pills-catalyst.py
python3 tools/test-zao-pills-rewards.py
python3 tools/test-zao-pills-transactions.py
```

管理员使用正式道具：`/zaotest give huazi.q4 1`、`/zaotest give neural_catalyst 1`，或 `/zaotest kit drugs` 领取含华子的药品包、`/zaotest kit materials` 领取含 5000 布与催化剂的材料包。管理员入口不改变原生布堆叠；`zao.status` 分别报告总体、华子及催化剂来源就绪状态。2026-10-04 已部署 0.2.1，华子与催化剂模块均就绪；现有 StackManager 配置布上限为 10000，本轮没有修改堆叠。上线细节及待验项目见[策划部署记录](../../docs/design/35-zao-pills-design.md)。


## 药品商店：0.2.2

2026-10-09服主确认24种成品药在独立“药品”分类买卖，2026-10-10已部署，真实玩家交易待验收。巨型蓝色药丸购买800、回收200；其余价格见[经济目录](../gui-shop/economy-v2-catalog.json)的药品行。`buy`、`sell` 和买卖开关属于GUIShop配置，不改药品配方、效果或来源表。药品默认清包保留，华子半根按实际剩余口数回收；普通药材和采集器不在此分类。

ZaoPills.Shop分块提供 `CanShopBuy(shortname,skin)`、`CreateShopItem(shortname,skin)`、`IsShopItem(item,shortname,skin)` 和 `GetShopConditionFactor(item,shortname,skin)`。只暴露已配置成品药，按短名和完整UInt64皮肤匹配，工厂返回1件未交付的正式物品；不自行扣币、发到玩家背包或投放战利品。仅允许规范名称及华子正确剩余口数名，拒绝蓝图、实例数据、失效/异常耐久、半根多件堆叠与无剩余口数。普通茶和马蹄铁不会变成药。

GUIShop逐商品 `ItemProvider=ZaoPills`、`UseProviderConditionFactor=true`；目录字段分别为 `provider` 与 `provider_condition_factor`。购买模块未就绪时在扣币前拒绝，交付失败沿用供应商品退款。回收倍率由药品模块提供，适配配置中的华子最大耐久/口数，不能通过关闭普通装备耐久折价获得满根金额。巨型 `boss_only` 仍限制配方和自然奖池，商店购买是服主批准的单独来源，不改成normal。

`/zaotest` 沿用服主2026-10-03明确要求的正式道具发放用途，不恢复独立测试身份；这些物品在身份层面无法与自然所得区分。技术测试在隔离替身中运行，运行目录探针创建后删除，不交付玩家或改变余额。部署和游戏内验收状态见[药品策划最新记录](../../docs/design/35-zao-pills-design.md)。

## 单档亚硝酸钠：0.3.0开发，0.3.1已部署

默认配方为粗制植物药基1份加矿物粉末2份产1颗，高档药基不能替代；只需两类材料，沿用台内填料/合成。物品 `sodium_nitrite` 使用基础抗辐射茶、稳定皮肤 `9100000000000000036`、中文名“亚硝酸钠”、堆叠2000，暂用原生茶图标。未加入自然成品投放或商店商品。

`respawn_profiles.csv` 独立映射 `item_id,use_message_key,respawn_message_key`，提示不支持占位符；数值和品质不放进持续药效 `drugs` 表。旧配置可以不含此表，但定义亚硝酸钠时必须同时提供唯一profile、产1颗的配方和两种指定原料。配方数量为正整数可配置，确认默认值为1/2。

服用触发自己的实际死亡，对应复活补满有效食物/水分上限；不额外回血，也不解除睡袋冷却。取消死亡退回实际药品，满包保留同一UID待退，重复回调/连接不重复补给。运行数据 `ZaoPills/Respawn.json` 的回执与Rust物品存档不能跨文件原子写入；缺失UID或不确定消费保留待核，不自动重建道具，详情见策划开发记录。

未来经验插件在 `OnEntityDeath` 同步调用 `ZaoPills.Call("IsZaoDrugDeathExperienceExempt", player, info)`；只有确实死亡且匹配本次亚硝酸钠 `HitInfo` 才返回true，碎玻璃不获得此豁免。此接口已准备，经验系统未接入，不宣称已实现免扣经验。

管理员可用既有正式接口 `/zaotest give sodium_nitrite 1` 获取道具；`/zaotest kit drugs` 也包含它。`zao.status` 新增 `respawnReady`、profile数量和待核记录数量。2026-10-10 21:55已增量合并新定义并部署0.3.1，保留原运行配置已启用项；开发模板仍默认关闭，不能用整份模板覆盖真实配置。游戏内服用/复活仍待验收。

离线检查：

```sh
python3 tools/test-zao-pills-respawn.py
python3 tools/test-zao-pills-transactions.py
python3 tools/test-zao-pills-runtime.py
python3 tools/test-zao-pills-config.py
python3 tools/compile-zao-pills.py
```

这些检查不热加载、不发道具、不操作玩家死亡；游戏内制作、原生服用、死亡保物与复活仍待验收。

## 单档碎玻璃：0.3.1已部署，游戏内待验收

默认配方为粗制植物药基2份加矿物粉末2份产1颗；高档药基不能替代，不需要浓缩物。稳定ID `broken_glass`，皮肤 `9100000000000000037`，基础抗辐射茶载体、堆叠2000、中文名“碎玻璃”，暂用原生茶图标。已接入配方二级菜单与简介，使用原生服用动作；未自动添加战利品来源或商店商品。

复用 `respawn_profiles.csv`，按物品ID选择行为：亚硝酸钠补满食水而不恢复血量，碎玻璃保存服用前实际血量/食水并在对应复活恢复一次。血量上限变化前先结算药效在线时间；1000上限时原350血恢复350，原万血且上限仍有效恢复万血，药效到期则按当前有效上限截断。食水同样不超有效上限，原来为空不会变满。已有Buff不重建/续杯，其他状态走普通死亡流程；睡袋、物品保护和活动结算沿用原规则。

消费/退款按对应正式药物身份和同一UID处理，待退或未结算回执不允许另一种重生药覆盖。持久化回执升级为Version2，新增物品身份及碎玻璃三项快照；Version1旧记录只迁移为亚硝酸钠，不凭空补出血量。回执与Rust存档的非原子限制及不确定消费人工核对规则继续适用，保存范围损坏时关闭服用，不默认补满。更新后不要直接降级至只能读取Version1的0.3.0代码。

可用既有管理员正式接口 `/zaotest give broken_glass 1`，或 `/zaotest kit drugs`。2026-10-10 21:55按服主授权增量部署，`respawnReady=True respawnProfiles=2 respawnReview=0`，运行源码与仓库一致；没有给在线玩家自动发药或操作其死亡。命令、原生服用、生命Buff与实际复活效果仍待服主游戏内验收，见[部署记录](../../docs/design/35-zao-pills-design.md)。

## 502胶水0.4.0

已确认四档减耗50%/80%/100%/100%、在线时长60/120/180/360分钟；至纯每5秒恢复当前手持装备当前可修复上限的1%，排除0耐久，不恢复永久损失。默认各档配方为同档药基2/4/8/16、矿粉2/4/8/16、高金20/50/100/200，至纯加催化剂1，单次产1瓶。原生茶载体、堆叠2000，中文名和独立简介；`/zaotest give durability.q4 1`使用现有正式道具接口。

`durability_targets.csv`列出80项当前已核对的普通枪械、弓弩、近战和采集工具。字段`reduce_wear`与`allow_repair`分别开关，不能两项皆0；删除行即退出名单。运行时要求真实短名、有耐久且可手持，任一非法绑定使耐久模块不可用，制作和服药拒绝。普通外观皮肤允许，本插件登记的所有模组身份先排除（包括猫爪和华子）；其他插件的特殊武器需另行集成身份例外，不靠中文名识别。仅作用于当前手持和本人药效，不修改护甲、燃料、弹药或修理台。

此表在schema1下可选，0.3.4旧配置不含502胶水时仍有效；有502胶水就必须提供非空名单及减耗效果。服用后比例、时长和修复周期保存为实例快照，改配表不重填已服药实例。默认通用药效结算每1秒，修复按5秒周期检查，切换不额外触发；无有效手持或无法交互不累积补修，服务器停顿最多补一次。若自定义通用结算间隔超过5秒，修复不会追补多次。

高金CSV的`stack_limit=100`仍是原版参照，实际填料/合成按运行时堆叠上限与容器限制。2026-10-12核对本服StackManager配置高金为1000，至纯200高金占1格；离线交易测试覆盖高金100与1000的五格制作及批量限制。源码交付阶段没有修改运行堆叠、商店价格、材料奖池或运行插件文件；随后授权部署的状态见下文。

`zao.status`新增`durabilityReady/durabilityTargets`。可用`python3 tools/test-zao-pills-durability.py --dotnet <本地SDK路径>`执行生产成员行为检查，配表、实际C#校验、交易和完整DLL编译沿用现有工具。源码和离线验证已完成；2026-10-12 00:41已按服主授权增量部署0.4.0，`durabilityReady=True/durabilityTargets=80`，原模块保持就绪。真实服药/磨损/恢复、提示与其他运行插件组合待游戏内验收。开发模板依旧默认关闭，不能覆盖运行配置。
