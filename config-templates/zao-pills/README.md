# 吃枣药丸配表

这些文件是开发示例，不是已部署的运行配置。策划依据为[吃枣药丸策划](../../docs/design/35-zao-pills-design.md)。示例包含 20 种药品变体、猫爪采集器及完整首版配方；所有名称与简介统一中文。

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

载体：植物药基用 Captain’s Log，粉末用 Coal，浓缩物和两种心脏用 Blood，蓝藻用 Paper Map，成品药用基础抗辐射茶，猫爪采集器用战斗刀。模组材料与成品堆叠 2000，工具堆叠 1。原版材料表中的堆叠是原版参照，不能借此改变原版物品或其他插件的堆叠规则。

`icon_key` 是稳定美术资产引用。[icons](icons/) 已包含 30 张专用透明 PNG，[资产清单](icons.manifest.json)记录映射、来源方式与哈希；它不是 `Item.iconImageId` 的 FileStorage CRC，也不是另一个物品身份。背包简介的原生附加标签尚需技术验证，CSV 简介已可供调制台及药效 UI 使用，不宣称直接替换原版详情底部简介。

2026-10-03：按服主批准的[风格总览](../../docs/design/assets/zao-pills/icon-study-v1.png)裁图，并使用内置 image_gen 补齐其余 14 张图标；[风格规范](../../docs/design/assets/zao-pills/icon-style-v1.json)及同目录提示词文件用于后续扩展。图片统一 512×512，主体居中，原版三种配料仍使用原图。运行目录为 Carbon 数据目录下的 `ZaoPills/icons/<icon_key>.png`。0.1.3 已接入背包、制作、药效和药品说明菜单；`zao.icons` 是管理员只读诊断，`zao.icons reload` 重新读取图标并刷新已有玩家物品，不发放或移动物品。

`python3 tools/prepare-zao-pills-icons.py` 检查覆盖、格式、透明度、安全边距与重复图片，并生成 64／128 像素预览，不部署。后续新增图标使用已完成单图作参考，逐张检查深浅底轮廓；文件校验不能代替视觉验收。服主已反馈游戏中存在毛边；初查发现总览裁图残留半透明灰底，粗制夜视药进入单图去灰边对照，其他资产仍待逐项视觉确认。

## 表与工程扩展

每张 CSV 的首行即正式字段顺序，导出后同名数组放在 JSON 根节点；`messages.csv` 导出为键值对象，`settings.json` 导出为 `settings` 对象，`schema_version=1`。完整字段与类型校验见[生成工具](../../tools/zao_pills_config.py)。

在已确认表结构上增加以下工程字段，用来实现已批准的二级菜单和阻止未知绑定投放，不改变配方或产量：

| 表 | 扩展字段 | 用法 |
| --- | --- | --- |
| `items` | `description_key` | 引用每个品质独立的中文简介；原版原料可为空 |
| `items` | `menu_family` | 一级药种菜单；夜视、呼吸、小／中／大药丸各自独立。它不同于药效互斥的 `group_id` |
| `material_sources`、`organ_targets` | `enabled` | 实体绑定及行为接口未可靠核实时为 0，不能因表内列出就自动投放 |
| `loot_container_rules` | 整张新表 | `rule_id,target_prefab,location_kind,pool_id,chance,selection_mode,enabled` |
| `loot_pool_entries` | 整张新表 | `pool_id,entry_id,item_id,amount,weight` |
| `cardroom_bounds` | 整张新表 | `room_id,x,y,z,size_x,size_y,size_z,world_seed,world_size`；实际测量的卡房边界，可为空 |

效果处理器白名单：`night_vision` 配 `green_daylight` 或 `daylight`；`underwater_breathing` 配 `free`；`max_health` 配 `total`。粗制／标准夜视是个人白天加绿色自研滤镜，精制／至纯是个人白天；这不是原生夜视仪的实际开关，绿色表现需要实机验收。`numeric_value` 对生命药表示总生命上限，其余两个当前填 1，不解释成倍率。

简介为静态文案，没有占位符。药效摘要和提醒可用 `drug_name,quality_name,remaining_time,remaining_seconds`；生命结束确认另可用 `max_health_before,max_health_after,current_health,health_after_cancel`。模板不执行表达式、属性访问或格式字符串。药效 UI 的实际结算数据由插件提供，不能在文案里写死恢复 100 血。

## 来源绑定与启用范围

示例整体 `settings.enabled=false`，全部来源行也为 `enabled=0`。这是未部署的开发交付：本机资源存在验证与玩家行为验收分别记录，不能因为导出成功就向正式经济自动投放。后续在完成对应技术验证和部署授权后，在配置副本中启用适用行。

已用本机清单核对 10 个矿点 prefab（普通／沙地／雪地石、金属、硫及 HQM）、4 个散矿、普通动物尸体、2 个水下箱、37 个活体目标路径；整鱼使用 9 个真实 shortname。路径统一完整小写。牛／公牛与羊要求 `adult_only=1`，幼牛、羔羊、螃蟹和水母不进入活摘列表。公牛是成年牛的原生实体变体，共用已确认的成年牛规则；不能把幼体 prefab 换名当成成年目标。

`crop_biomes.crop_id` 使用原版收获物短名，因此大麻对应 `cloth`，其余对应玉米、土豆、南瓜、小麦、五色浆果与三种花的收获物短名。野生植物固定最低品质 2 个；玩家种植为 `2 + H`，品质才使用群落矩阵。这张表不额外为蘑菇提供药基。

动物尸体行使用尸体 prefab。战斗 NPC 尸体共用实体类型，因此 NPC 来源行使用原活体 prefab：实现必须通过已保存的死亡来源身份匹配；没有来源记录时不发奖励，不能只看到通用 NPC 尸体就判为普通科学家。常规战斗科学家给 2、重装给 4，商人、和平卫士、Boss 和活动 NPC 没有通用兜底奖励。

兔子、松鼠、青蛙、海龟尚未定位独立可刨尸体 prefab，其 `corpse.pending.*` 行保留已确认数量和原物种实体，禁用等待真实可刨尸体／来源追踪；不能把死亡或受击当成成功刨取。鸡圈鸡的活体单独列出，不凭不存在的专用尸体名称补造来源。

## 战利品规则

每个新自然容器只进行一次规则抽奖，开关箱、腾空、重载都不能重抽。`weighted_one` 中奖后从池中按权重取一项，`bundle` 中奖后一起添加池中全部条目；**不能把原料包拆成两次独立概率**。原版内容保留。额外条目整包放不下时整包跳过，并记录本次已处理；不挤掉原物品、不掉地或等玩家取走后补发。

| 规则 | 一次中奖概率 | 中奖结果 |
| --- | ---: | --- |
| 路边普通桶 1／2 | 0.02 | 一瓶粗制药：夜视 50、小药丸 30、呼吸 20 权重 |
| 路边普通板条箱 | 0.10 | 同一粗制池 |
| 卡房普通板条箱 | 0.50 | 浓缩物 2 + 粉末 4 |
| 军事箱 | 0.75 | 浓缩物 4 + 粉末 8 |
| 精英箱 | 1.00 | 浓缩物 8 + 粉末 16 |

`location_kind=road`、`cardroom`、`any` 是行为限定，不是根据外观判断。当前示例全部禁用；卡房普通箱必须有明确卡房位置判定或配置边界才能启用，不能把所有 monument 都认作卡房。`any` 仍只允许可靠确认的原版自然刷新，不能扩展管理员生成、自定义 Boss／活动或玩家容器。军事箱和精英箱的其他原生变体、海上桶等只在实际分类核实后补规则，未列出的 prefab 默认无额外奖励。红色油桶、武直箱、坦克箱没有普通粗制成品规则。蓝藻、心脏和高级药基不进入箱池。

`cardroom_bounds.csv` 目前只有表头，没有猜测当前地图的坐标。每行使用世界坐标中心 `x,y,z` 和轴对齐包围盒的完整尺寸 `size_x,size_y,size_z`，长度单位与游戏世界一致；中心可为负数，尺寸须为正有限数。`world_seed` 使用原生有符号 Int32，`world_size` 为正 Int32。插件必须先筛选匹配当前地图 Seed 与 Size 的边界，再检查箱子位置；边界为空或地图不匹配时不套卡房奖励。换图或清档后须重新测量，不能沿用另一个地图的旧边界。区域重叠不会增加抽奖次数，同一容器规则仍只抽一次。

与 BetterLoot 整合时必须确定唯一奖池投放方和刷新完成时序，避免两个插件各抽一次；本交付没有修改 BetterLoot 运行配置。巨型药丸没有配方，也不在普通箱池中；Boss 来源仍需后续具体绑定。

## 验证范围

测试覆盖已确认完整配方与时长、每种药的独立简介、精确 UInt64 身份、药基等级严格匹配、矿点配额、鱼种与蓝藻概率、一次抽奖的粗制池及原料整包语义、Boss 输出限制、交叉引用、模板场景、重复绑定、无效概率、CSV 转义、错误导出保留旧文件和确定性重新生成。它们不等于服药、视效、活摘、尸体钩子、客户端图标或插件重载的游戏内验收。
