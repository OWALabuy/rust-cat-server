# MeteorShower 来源与修改说明

本服流星雨完整首版，版本 1.0.3（2026-10-04 已部署，含此前 1.0.2 的 i18n）。活动规则、管理员测试命令、矿体实例管理、固定库存、逐次资源结算、C4 预留、审计和清理由本服实现。玩法以[专项策划](../../docs/design/41-meteor-shower-event.md)为准；调度、安全选点、斜向坠落、独立箱子期限和恢复日志由本服实现。单矿后端沿用本仓库已验收原型 MeteorShowerPrototype 0.2.2，并补充可配置预算、耐久返还票据与恢复状态；原型源码保留为历史。

## 局部代码复用

`SetScale` 的实体 `localScale`、`networkEntityScale` 及网络更新写法改编自 WhiteThunder 的 **Entity Scale Manager 3.0.0**：

- [上游项目](https://github.com/WheteThunger/EntityScaleManager)。
- 核查固定提交：`ecec14a58b05e22f4508e04b7e41bf3134945bd2`。
- [对应源码](https://github.com/WheteThunger/EntityScaleManager/blob/ecec14a58b05e22f4508e04b7e41bf3134945bd2/EntityScaleManager.cs)的 `SetEntityScale`。
- [对应许可](https://github.com/WheteThunger/EntityScaleManager/blob/ecec14a58b05e22f4508e04b7e41bf3134945bd2/LICENSE)，MIT，Copyright (c) 2021 WhiteThunder。完整文本保存在 [MIT-EntityScaleManager.txt](../licenses/MIT-EntityScaleManager.txt)，缩放桥接旁也保留文本，单文件部署时仍保留声明。

修改范围：只接收已创建的本插件矿体和非 1 的正数统一缩放；使用立即更新；不引入上游缩放命令、通用实体管理、持久化或旧 Sphere 迁移。没有安装或修改运行端 Entity Scale Manager，也没有将完整上游插件改名为本服插件。

密码箱解锁局部沿用本服 `OilRigWaves.UnlockCrate` 的停止破解、单实体旗标与 `isLootable` API 用法；未复用其油井增援、卡奖励或场次管理。BetterLoot 的 `ShouldBLPopulate_Container` 是已有公开协作钩子，调用它阻止本场箱子二次填充，不复制或修改上游奖池代码。

本服 `DomeEvent` 的 Harmony 安装、异常解除和仅处理自身实体的写法作为接口使用参考；不复用其战斗、领奖、箱子或活动状态。没有使用商业流星插件源码、素材或外部游戏资源副本。

本服其余独立部分暂不额外授予公开许可。复用部分继续遵守其 MIT 许可。

`MeteorShowerAdminView` 沿用本仓库 `MeteorShowerTestView` 的管理员定位与安全站位检查，传送复用已安装 NTeleportation 的公开实现接口；不复制其上游源码。新增网络诊断与客户端副本同步仅操作本插件现存落地矿，不改变矿量或经济结算。1.0.1 选点改为服主新确认的天然资源/河流放行、原生禁建碰撞体检测；未引入外部插件代码。

1.0.2 提示语使用本服既有 Oxide/Carbon `lang.RegisterMessages` 和按玩家语言查表能力独立接入，不复用外部插件翻译。辅助插件 0.1.2 新增服务端顶部传送及中英文提示；顶部模式根据服主验收要求不检查站位/碰撞，多人时只定位唯一在线管理员，不提供玩家权限、自动无敌或免费物资。

1.0.3 地图呈现参考本地 `src/third-party/raidable-bases/RaidableBases.cs` 的圆圈/名称配对及本服 `DomeEvent` 原生标记 API 用法。独立实现每矿登记、分档配置、语言标签、失败隔离、重试和成对清理，未复制 RaidableBases 的实现代码、持久化、战斗或素材；不改变其原目录许可。仅调用 Rust `MapMarkerGenericRadius`/`VendingMachineMapMarker` 公共 API，不安装新的标记插件。
