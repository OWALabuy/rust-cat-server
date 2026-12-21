# Raidable Bases 本服桥接修改

上游作者 nivex；本地源码标记版本 3.2.0；项目页 https://umod.org/plugins/raidable-bases 。上游及本地修改沿用 GPL-3.0-or-later；许可证正文见 `src/licenses/GPL-3.0.txt`。确切上游提交与原始补丁基线尚未找到，不能把本地文件当作未修改的上游发布件。

2026-09-22：本服已有 Kitty bridge v1，提供请求校验、生成、取消与状态接口，供 KittyRaidExtensions 实现猫币购买和私人 PVE 突袭。

2026-09-25：桥接升级到 v2。新增按箱子、领地柜、熔炉、冰箱、衣柜分别投放的本服战利品计划，缺少可选容器时跳过该类；缺少箱子或领地柜、容器放不下时生成失败。新增每场私人基地的地图标记名称与颜色。普通 Raidable Bases 事件继续使用原有战利品与标记路径。

2026-09-25：桥接升级到 v3。爆炸物从单格加权抽选改为逐行固定投放，允许分成多格；固定奖励在普通箱子放不下时转入领地柜。三档奖池同时扩充枪、零件、弹药、医疗品、基础资源和爆炸物。

2026-09-25：桥接升级到 v4。新增整座基地只执行一次的 Tea 组，有冰箱时总计 1–2 瓶；校验禁止其他组配置茶，避免容器数量放大产出。新增独立奖池校验接口，使尚无模板的档位也能校验物品配置。

2026-09-26：桥接升级到 v5。新增每场随机总格数区间，保底和可选容器计入同一预算，按实际占用格数补齐普通箱子。新增 CopyPaste 模板容量预检与生成后容量复查，保持爆炸物保底和整场茶限额。

运行端升级必须同时部署本文件对应的 `RaidableBases.cs`、`KittyRaidExtensions.cs` 和三档奖池。v5 接口与旧版本不兼容；切换并用管理员免费生成验证。

2026-10-02：适配 Rust 十月更新，将炮塔、枪陷阱、SAM 的 `onPreItemRemove` 委托及回调签名增加 `BasePlayer` 参数；既有弹药处理逻辑不变。此次变更已部署到运行端，编译及实战待核。

2026-09-26：Kitty bridge v6 新增无购买者公共生成入口；继承本服奖池、地图颜色和容量校验。公共活动首次有效攻击由扩展保存 Rust 队伍快照，核心在伤害及搜刮入口执行归属约束，不使用 Friends/Clans 或后续队伍变动扩大权限，归属保持到活动结束。扩展负责每档配额和冷却，继续复用 GPL 上游选址、CopyPaste 队列和实体清理。

2026-09-26：修复自定义 Kitty 标记绕过原生名字与剩余时间选项的问题，使用英文难度文案并同步扩展期限；补充 ContainerIOEntity 的无掉落清空，公共无主到期禁止完成后 TC 掉落。继续使用原生清理流程。

2026-11-06：Rust 更新移除了旧树附属物字段和 SAM 目标列表位置。局部复用 [uMod 上游3.2.4](https://umod.org/plugins/raidable-bases) 的 `RespawnInfo` 与 `HandleHiveAt`，记录树附属物数组、实际存活附属物及原生成概率，恢复后保留原配表；蜂巢按当前树的附属物集合匹配，只处理关联蜂巢，保留未关联蜂巢。SAM 改读 `SamSite.serverTargets`，保留既有范围、归属与防御模式过滤。不整体升级上游，不移除本服 Kitty bridge；代码继续沿用 GPL-3.0-or-later。上游原件及部署哈希见 [更新清单](../../../manifests/update-2026-11-06.json)。

2026-12-04：本服独立适配 Rust build27133316 移除的 `ConVar.AI.useUnityNavmesh`，删除旧 Unity 导航分支及其专用目标方法，沿用已有 RustNavigation/RustNavAgent 的采样、目标设置和地图重建路径。蓝图物品通过 `ItemManager.FindItemDefinition("blueprintbase")` 获取，替代已移除的 Workbench 接口；原版旧方法内部也是该物品定义查找。保持 Kitty bridge、奖励和 PVE 规则；不是整体上游升级。新版真实 DLL 编译和代码路径检查已进行，NPC 寻路、生成与蓝图奖励仍待开服实测。

本服语言适配使用请求者的语言回复命令，归一俄语地区码，补登记缺失的公告、拒绝原因和 HUD 倒计时键，并修正两处默认颜色标签。共享 Kitty 标记使用中英俄三语归属标签与国际分钟单位 `m`。方位按收件人显示。Kitty 公告和附近基地提示通过 `GetKittyRaidLabel` 读取实际档位，管理员绘图仍保留模板名。俄语词条见 [ru/RaidableBases.json](../../../config-templates/pve-essentials/lang/ru/RaidableBases.json)。不改变归属、进入条件、奖励或伤害规则。
