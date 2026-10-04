# ConvoyEvent 来源与范围

2026-09-26。独立实现本服已确认的道路车队事件，商业玩法参考为 Adem 的 [Convoy](https://codefling.com/plugins/convoy)。未取得、读取、复制商业插件代码、预设或素材，不声称与原版功能或实现等价。

本服局部复用/适配：`DomeEvent.cs` 的登记令牌、精确实体保护、PreventLooting Harmony 兼容、原生密码箱标志和原生科学家初始化方式；这里重新组织为独立的车队生命周期。游戏 API 由本地 Rust/Carbon 程序集验证。

地图展示参考本服 RaidableBases 的圆圈加名称表现与 5 秒更新节奏，通过 Rust 原生 MapMarkerGenericRadius、VendingMachineMapMarker API 独立编写；未复制其 GPL 源码。圆圈是视觉定位提示，并非经校准的 150 米比例范围；名称标注实际交战半径。

运行依赖：TruePVE、PreventLooting、BetterLoot、MobileEventCombat、MobileEventRewards。主箱沿用现服原生/BetterLoot普通密码箱填充，共享奖励组件按已确认四档规则额外结算活动卡及直升机烟雾弹；车队不直接调用OilRigCards注册箱。坦克/武直战斗和提前掉落由自研MobileEventCombat登记管理。现有基础插件的许可不因此改变。
