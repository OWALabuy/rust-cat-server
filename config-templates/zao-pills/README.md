# 吃枣药丸（`ZaoPills`）配置模板说明

对应插件源码：[ZaoPills.cs](../../src/plugins/ZaoPills.cs)，完整玩法、配方、掉落与数值基准见 [吃枣药丸系统文档](../../docs/systems/zao-pills.md)，主题文案对照见 [反差文案库](../../docs/ideas/copy-library.md)。

## 目录结构

- [ZaoPills.json](ZaoPills.json)：完整 `schema_version = 1` 配置模板（含全部原料、持续药效茶、华子/二手烟/整根吸/酱香烟屁股、单档亚硝酸钠与碎玻璃、4 档速效救心丸、4 档百忧解、单档加班特饮、猫爪采集器、神经催化剂及中英俄三语 `messages_en` / `messages_ru`）。为防止误导入空测环境直接改写经济，模板内 `settings.enabled` 与投放规则默认关闭，实际运行以 `carbon/configs/ZaoPills.json` 为准。
- [icons/](icons/) 与 [icons.manifest.json](icons.manifest.json)：30 张 512×512 透明 PNG 专用图标与哈希清单（风格规范见 [icon-style-v1.json](../../docs/assets/zao-pills/icon-style-v1.json) 与 [icon-study-v1.png](../../docs/assets/zao-pills/icon-study-v1.png)），部署至 `carbon/data/ZaoPills/icons/<icon_key>.png`，可用 `python3 tools/prepare-zao-pills-icons.py` 校验尺寸、透明度与边距。

## 关键配置约束

- **物品身份不可重排**：所有自定义物品通过 `native_shortname + skin_id`（`9100000000000000001` 起）唯一绑定，改名或调整文案时不得修改既有 `skin_id`。
- **存档与热重载保护**：运行态统一保存在 `carbon/data/ZaoPills/State.json`（含三态 `stateLoadFailed` 硬写锁保护），最近一次通过校验的配置快照保存在 `ZaoPills/LastValidConfig.json`。
- **编译与诊断**：
  - 离线真实 DLL 编译校验：`python3 tools/compile-monument-events.py ZaoPills`
  - 管理诊断命令：`zao.status`、`zao.icons`、`zao.icons reload`、`/zaotest`（测试产物严禁混入正式玩家经济）。
