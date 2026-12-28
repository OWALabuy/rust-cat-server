# CatBuildSites 3D Web 编辑器

纯静态 Three.js 可视化场地编辑器，零后端、跨框架（Carbon / Oxide、Linux / Windows 通用），用于拼装空岛、飞艇、海岛与掩体地堡并导出标准 `CatBuildSites` 预设 JSON。

## 使用方法

1. **直接打开**：双击 [index.html](index.html)，或在本目录运行任意静态服务（如 `python3 -m http.server 8765` 后访问 `http://localhost:8765`）。
2. **拼装与预览**：
   - 顶部下拉框可直接载入全部 9 套内置预设进行魔改，或点「空白」从单块停机坪起拼。
   - 左侧「零件库」包含实测真实比例的停机坪、大/中/小岩石、悬崖、热气球、风车、灯塔、探照灯、警示灯与棕榈树。
   - 视口支持 `W` 移动、`E` 旋转、`Q` 切换世界/局部轴、位移与角度吸附、`X / M` 轴对称镜像、`Ctrl+D` 复制、`Ctrl+Z / Ctrl+Y` 撤销重做，以及实时**停机坪甲板穿模检测**。
   - Rust 原生联机协议不同步实体 `localScale`，因此本编辑器不提供缩放，确保所见即所得。
3. **导出并导入服务器**：
   - 点右上角「导出 JSON」得到 `<Id>.json`。
   - 放入你服务器对应的 `CatBuildSites/presets/` 目录（Carbon 为 `carbon/data/CatBuildSites/presets/`，Oxide 为 `oxide/data/CatBuildSites/presets/`）。
   - 游戏内管理员执行 `/site reload`，即可使用 `/site preview <Id>` 和 `/givesite <player> <Id>`。
