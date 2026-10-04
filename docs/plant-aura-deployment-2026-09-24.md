# Plant Aura 实机部署与验收

日期：2026-09-24。对应源码提交起点 `fbfb969`；帮助文字更新至 0.1.1。

- 0.1.0 首次复制到 `carbon/plugins/PlantAura.cs`，SHA-256 为 `6d0570f655ae8f369f3dbc573ca30a50b6ffe76d19be52d4085b65eafeefa494`。Carbon `c.plugins` 显示已加载，失败插件 0 个。
- 玩家初轮实机操作反馈“成功了，效果不错”；尚无逐项背包、基因、权限和并发计数记录，不能据此判定完整验收通过。
- Farm Tools 的一次性帮助由其 `CanTakeCutting` 钩子触发，和 `/paura` 命令无关。服主决定卸载 Farm Tools；RCON 执行 `c.unload FarmTools` 成功，运行文件已移至忽略目录 `carbon/backups/removed-plugins/FarmTools-20260924.cs`。手动的 `/clone`、`/cloneall`、`/harvestall`、`/plantall`、`/genes` 随之不可用。历史源码和 MIT 声明仍留仓库。
- 2026-09-25 按服主要求清理卸载后的旧授权：从 `default` 组撤销 `farmtools.clone`、`farmtools.clone.all`、`farmtools.harvest.all`、`farmtools.plant.all`、`farmtools.genes`，执行 `server.save`。复核默认组已无这五项，持久化用户与组权限数据均无 `farmtools.` 残留；未重新加载 Farm Tools。
- Plant Aura 0.1.1 增加分行中英文 `/paura help` 与简短错误提示，源码和运行文件 SHA-256 同为 `0323237dd4f7a06ef34fc33fd809c877c838177f887a0f2572fa26dd34d47d89`。0.1.0 运行文件备份在 `carbon/backups/plant-aura-20260924-v0.1.0.cs`。
- Carbon `c.plugins` 显示 Plant Aura 0.1.1 已加载、Farm Tools 不在加载列表、失败插件 0 个。`carbon/lang/en/`、`carbon/lang/zh/`、`carbon/lang/zh-CN/` 的 PlantAura 语言文件均生成新版帮助与错误消息。
- 玩家在游戏聊天框确认 `/paura help` 分行显示正常，也没有再弹出 Farm Tools 帮助。
- 玩家专门用不同基因的南瓜克隆体测试续手，反馈严格匹配基因；切换到工具时光环正常关闭。尚未取得逐项库存计数或无基因道具的测试结果。
- 玩家用未成熟作物测试 `/paura c`，反馈可取得克隆体；母株后续状态尚未核对。
- 主背包只剩 3 个空格时，玩家测试 `/paura h`，反馈提示空间不足并跳过该株；多产物、已有堆叠空间和地面产物仍需单独核对。

游戏内仍须验证各模式与 1–4 米范围、其他生长阶段的取克隆及母株状态、无基因道具续手、最后一颗种苗的库存计数、满包多产物、墙后和他人农田、双人同时操作，以及死亡／断线／重载关闭。服务端编译和插件列表不能替代这些实机结果。
