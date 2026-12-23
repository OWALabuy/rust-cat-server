# 胜利广场 · 大猫凝视碑配置模板

## 文件说明

- `VictoryPlaza.json`：插件主配置模板，对应运行路径 `carbon/configs/VictoryPlaza.json`。
- `victory_plaza.json`：对称粗野主义高台与方尖碑毛坯建筑模板，对应运行路径 `carbon/data/copypaste/victory_plaza.json`。
- `bigcat.png`：`1024x512` 大猫凝视碑宣传海报（对应 `sign.pictureframe.xxl`），部署时复制到 `carbon/data/VictoryPlaza/bigcat.png`。

## 部署与替换海报

1. 将 `victory_plaza.json` 放入 `carbon/data/copypaste/victory_plaza.json`。
2. 将本目录下的 `bigcat.png`（或自定义 `1024x512` PNG，对应 `sign.pictureframe.xxl`）放入 `carbon/data/VictoryPlaza/bigcat.png`（可通过配置项 `Poster PNG filename inside carbon/data/VictoryPlaza/` 更改文件名）。
3. 部署 `src/plugins/VictoryPlaza.cs` 到 `carbon/plugins/VictoryPlaza.cs` 后自动选址落成；或由管理员在游戏中执行：
   - `/vp spawn here`：在当前位置与朝向落成
   - `/vp rebuild`：原地重建（修改 `victory_plaza.json` 后生效）
   - `/vp reposter [文件名]`：刷新广场全部画框海报
   - `/vpimg <文件名>`：对准任意画框直接贴本地图片
   - `/vp tp`：传送至胜利广场正前方
   - `/vp status`：查看坐标、实体数、献花台与画框状态

## 自定义精装流程

1. 管理员找空地执行 `/paste victory_plaza` 加载当前毛坯，或从零搭建新的对称广场（仅使用免费原版建筑与装饰物）。
2. 如在建筑中自行放置了 `frankensteintable`（献花台）与 `sign.pictureframe.xxl`（画框），插件落成时会自动接管它们，无需关闭默认配置。
3. 精装完成后站在广场中心面朝正前方执行 `/copy victory_plaza`，再执行 `/vp rebuild` 即可原地替换；如有需要可同步微调 `VictoryPlaza.json` 中 `Dynamic props` 开关或局部偏移。
