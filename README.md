# 小猫咪 PVE：服务端策划与插件源码

本仓库用于私有管理“小猫咪 PVE”Rust Carbon 服务器的核心策划、自研插件源码、必要的第三方插件适配、配置模板与运维手册。

- 看全服玩法现状与待办：[docs/overview.md](docs/overview.md)
- 看开发、编译、部署与更新流程：[docs/ops/repository.md](docs/ops/repository.md)
- 看清档步骤与保留数据清单：[docs/ops/wipe-guide.md](docs/ops/wipe-guide.md)
- 看协作与代码规范：[AGENTS.md](AGENTS.md)

## 目录结构

| 路径 | 内容 |
| --- | --- |
| `docs/overview.md` | 全服定位、已上线系统地图与当前待办 |
| `docs/systems/` | 已上线核心系统的现行规则、数值与命令（按系统维护，原地更新） |
| `docs/ideas/` | 未开发玩法策划与反差文案库 |
| `docs/ops/` | 服务器配置基线、清档手册与仓库开发规范 |
| `docs/assets/` | 图标与 UI 预览素材 |
| `src/plugins/` | 自研 Carbon 插件源码 |
| `src/third-party/` | 本地修改过的第三方插件（保留原许可与 `NOTICE.md`，详见 [src/README.md](src/README.md)） |
| `config-templates/` | 去除凭据与玩家数据的配置示例模板 |
| `manifests/` | 服务器版本更新与文件哈希清单 |
| `tools/` | 离线真 DLL 编译脚本、`check-repo.py`、配置生成与重启脚本 |
| `start-public*.sh` | 服务端启动脚本（依赖未入库的 `public.env` 与本机环境） |

## 运行目录与本地检查

工作区中的 `carbon/`、`server/`、`backups/`、`logs/`、凭据与服务端二进制均被 `.gitignore` 忽略。**编辑 `src/` 不会自动生效，复制到 `carbon/plugins/` 会触发 Carbon 热加载。**

提交前运行：

```sh
python3 tools/check-repo.py
git status --short
```

本仓库为私有仓库，不添加覆盖全库的统一许可证；各源码及修改过的第三方插件分别保留原许可声明。
