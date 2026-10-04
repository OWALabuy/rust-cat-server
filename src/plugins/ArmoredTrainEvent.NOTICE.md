# ArmoredTrainEvent 来源与边界

本服独立实现的活动插件。玩法参考 Adem 的商业 [Armored Train 商品公开介绍](https://codefling.com/plugins/armored-train)；没有使用其商业插件源码、预设或素材，不宣称是作者原版或全功能兼容替代。

局部复用/适配本仓库 `DomeEvent.cs`、`OilRigWaves.cs` 的实体身份账本、TruePVE 精确伤害决策、PreventLooting 方法补丁、Item.MoveToContainer 防自动搬运、密码箱 flag 控制和纯规则提取测试模式。列车轨道编组、驻车守军、交接与独立刷新控制为本次实现。没有将这些本地复用说成全部从零原创。

地图交互参考本地 `KittyRaidExtensions.cs` 与 `src/third-party/raidable-bases/RaidableBases.cs` 的“位置圆圈＋名称标记”呈现方式；独立调用 Rust 的 MapMarkerGenericRadius / VendingMachineMapMarker API，没有复制 RaidableBases 的实现代码或素材。RaidableBases 原上游许可与修改声明继续由其原目录 NOTICE 管理；本声明不改变原上游许可。

游戏 API 的签名与生命周期通过服务器现有 Assembly-CSharp.dll 离线核验。没有把游戏反编译源码复制进插件。服务端二进制、运行配置和玩家数据不随本插件加入版本库。

当前开发源码为尚未部署的 0.2.0 四档实现；此前0.1.0已获授权部署并部分验证巡逻，记录见开发文档。0.2.0复用本服MobileEventCombat陆空战斗与MobileEventRewards结算接口，不包含商业插件实现。可编译和规则测试不等于列车平台可登、射界可清、火力行为、地图显示或服内兼容已经验收。
