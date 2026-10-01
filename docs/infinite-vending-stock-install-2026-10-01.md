# Infinite Vending Stock 安装记录（2026-10-01）

## 需求与范围

服主要求解决强盗营地、渔村等安全区 NPC 售货机库存少、补货慢的问题，已授权使用 Infinite Vending Stock 原版行为，不增加额外魔改，仅检查并处理初始化自重载。涉及便利减负与成长经济：大幅提高 NPC 商品供应和收购吞吐量，肥料等兑换废料的单位时间收益可能增加；保持上游交易单价、扣费与原生价格机制，不额外放开玩家权限。

## 实现与来源

[第三方修改声明](../src/third-party/infinite-vending-stock/NOTICE.md)记录上游来源、GPL-3.0-or-later 许可和文件哈希。作者、插件名称及上游版本 1.0.3 保留。唯一行为变更：删除 `OnServerInitialized` 中的 `o.reload InfiniteVendingStock`，避免初始化主动再次加载自身；没有为了观察而在正式服执行原版自重载。

其余全部沿用：已有 NPC 库存设为 100 万，交易后下一 tick 补回；排除可租售货机。不增加安全区筛选、缺货条目重建、新生成实体处理、卸载恢复、购买等待加速。没有新增玩家权限、命令、配置或数据。没有替换既有插件或迁移旧玩家能力。

## 技术验证与部署

- 部署前核对当前 `c.plugins` 无此插件，运行目录无同名文件；未发现其他插件承担 NPC 无限补货。TruePVE 有用于租赁交易保护的同名钩子，不据此认定冲突；本插件保留上游租赁售货机排除。
- 使用本机 `/tmp/dotnet-portablemini/dotnet`、真实 `RustDedicated_Data/Managed` 与 `carbon/managed` 编译通过：0 错误、4 条程序集版本冲突警告。没有修改服务端 DLL。
- 20:27:51 新建 `carbon/plugins/InfiniteVendingStock.cs` 热加载文件，部署时再次确认无旧文件，源码与运行文件 SHA-256 一致：`6b486bcf9715e7b48d8fd246284f9ee0786d2313b5c807aa60243ef6487e7bac`。
- 原始下载和部署日志起始偏移保存在忽略的 `carbon/backups/infinite-vending-stock-20261001-202751/`，不纳入 Git。
- Carbon 日志确认 `Loaded plugin Infinite Vending Stock v1.0.3 by Rustic`；两次复核 uptime 47 秒与 1 分 20 秒，运行列表无失败或卸载插件，未显示钩子异常。观察窗口中该插件仅一条加载日志，未见反复重载或该插件相关错误；此结果不代表实际交易验收。

- 仅新增本项源码、声明及安装记录进入暂存；审阅本项 staged diff，`git diff --cached --check` 通过。`python3 tools/check-repo.py` 已运行，但仓库现有其他策划文档引用了尚未跟踪的 33／34 号设计文件，检查因此未通过；未改动或暂存其他任务文件。

## 游戏内验收与回退

目前没有代替玩家购买或注入测试物品；不能把编译、加载当成实际交易通过。普通玩家需确认强盗营地／渔村／前哨站展示库存、实际交易扣费与到账、连续购买补回、批量购买和多人交易；背包满、无人机交易及重启后的表现仍待游戏内验收。

停用时移出运行插件并执行 `c.unload InfiniteVendingStock`。原版没有卸载库存恢复，卸载不会自动撤回已设成 100 万的现有物品数量；不能承诺卸载后立刻恢复原版限购，需要另行核实原生刷新／重启后库存，不能通过清空 NPC 库存影响正在进行的交易。
