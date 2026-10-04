# 小猫咪 PVE：服务端策划与插件源码

当前服务器介绍、双语进服欢迎语及 LocalLab 移除状态见 [2026-09-23 运维记录](docs/server-info-2026-09-23.md)。

本仓库用于私有版本管理：策划、非公开插件、必要的第三方适配源码和运维说明。首次建立于 2026-09-22；此前没有 Git 历史，所以初始提交是当前文件的基线，不是此前修改的逐条还原。

从 [策划工作台](docs/design/README.md) 开始阅读玩法；从 [仓库说明](docs/repository.md) 了解开发与发布流程。

## 目录

| 路径 | 内容 |
| --- | --- |
| `docs/design/` | 定位、需求、提案、决定及玩法细案 |
| `docs/` | 安装记录与仓库交接说明；旧安装记录代表当时状态 |
| `src/plugins/` | 自研插件源文件，初始收录 LocalLab、KittyRaidExtensions |
| `src/third-party/raidable-bases/` | 本地已修改的 RaidableBases 快照，与自研源码分开保存 |
| `manifests/` | 安装文件版本与哈希清单、源码快照对应关系 |
| `config-templates/` | 无真实凭据的配置示例 |
| `tools/check-repo.py` | 检查版本库边界、文件格式与文档链接 |
| `start-*.sh` | 已有启动脚本；需要本机服务器程序和实际配置，不自动运行 |

## 与运行目录的关系

当前工作区同时有 `carbon/`、`server/`、游戏程序、存档和日志。这些运行文件全部忽略，不会因为执行 `git add .` 自动进入仓库。

**编辑 `src/` 不会热加载；编辑 `carbon/plugins/` 可能立即生效。** 后续插件在 `src/` 开发，经验证后再部署到运行目录。当前源码为现有运行文件的完整复制，未移动或修改运行文件。

没有导入现有插件配置、玩家账户、Economics 余额、权限存档或地图。配置由其他任务继续维护；需要版本化时，先把去除凭据和玩家数据的模板放入 `config-templates/`。

## 本地检查

```sh
python3 tools/check-repo.py
git status --short
git diff -- docs/design
git diff -- src
```

首次暂存文件后即可运行检查。启动脚本执行前确认环境：`start-local.sh` 是关闭 EAC 的本机测试入口，不能作为公网启动模板；`start-public-wireguard.sh` 依赖本机 WireGuard 地址。克隆仓库本身不等于恢复一个完整游戏服务器。

## GitHub 与源码来源

目标为 **Private 私有仓库**，不要选择 Public。本次仅建立本地仓库，尚未创建 GitHub 仓库、设置远程或上传内容。

不添加覆盖全部文件的 MIT 等统一许可证。已有源文件声明继续保留；修改过的第三方文件单独记录来源和许可。无改动的第三方插件仅记录版本/哈希，不把整个下载目录入库。详见 [来源说明](src/README.md)。
