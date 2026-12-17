# 仓库开发、部署与更新规范

## 1. 目录边界

| 路径 | 用途 | 是否入 Git |
| --- | --- | --- |
| `src/plugins/` | 自研 Carbon 插件源码 | 是 |
| `src/third-party/` | 本地修改过的第三方插件（保留上游许可与 `NOTICE.md`） | 是 |
| `config-templates/` | 去除凭据与玩家数据的配置示例模板 | 是 |
| `docs/` | 活文档（总览、系统真相、未来策划、运维手册与素材） | 是 |
| `manifests/` | 服务端版本更新与插件哈希清单 | 是 |
| `tools/` | 离线编译脚本、`check-repo.py`、图标/配置生成与重启脚本 | 是 |
| `carbon/`、`server/`、`backups/`、`logs/`、`public.env`、`.rcon_local.py` | 运行文件、玩家数据、存档、凭据与二进制 | **严禁入库** |

---

## 2. 插件开发与部署流程

> **重要**：编辑 `src/` 不会影响运行中的服务器；修改 `carbon/plugins/` 会触发 Carbon 立即热加载。

1. **源码修改**：在 `src/plugins/` 编写或修改插件；同步维护 `config-templates/` 对应示例（改玩法数值只改配置不改代码）。
2. **离线真 DLL 编译**：
   ```bash
   python3 tools/compile-monument-events.py \
     --dotnet /home/owalabuy/.cache/codex-zao-pills-sdk/8.0.425/dotnet <PluginName>
   ```
   *必须零错误编译通过。*
3. **仓库体检与提交**：运行 `python3 tools/check-repo.py`，审阅 `git diff`，仅暂存并提交本任务文件。
4. **安全部署**：
   - 先用 `diff` 比对 `src/plugins/<Name>.cs` 与 `carbon/plugins/<Name>.cs`，确认不覆盖他人未合并改动。
   - 备份原运行文件到 `backups/`。
   - 使用原子替换部署：`cp src/plugins/<Name>.cs carbon/plugins/<Name>.cs.tmp && mv carbon/plugins/<Name>.cs.tmp carbon/plugins/<Name>.cs`。
   - 检查 `carbon/logs/Carbon.Core.log` 确认零错误重载（若插件语言文件占位符有变，同步备份并清理旧 `carbon/lang/*/<Name>.json` 让 Carbon 重建）。

---

## 3. Rust / Carbon 版本更新流程

1. 停服与停每日重启定时器，做完整 SHA-256 离线备份；确保 `carbon/config.json` 中 `SelfUpdating.Enabled` 与 `HookUpdates` 保持 `false`（禁止 Carbon 脱离 Rust 版本单独自更新）。
2. 用 SteamCMD 在隔离临时目录拉取新版 Rust 服务端，下载对应 Carbon `production_build` 压缩包，仅原子替换二进制（不动配置、数据与插件目录）。
3. 使用新 DLL 批量离线编译全部运行插件，修复 API 变更后再开服，并将更新结果与文件哈希归档至 `manifests/update-<日期>.json`。

---

## 4. 文档维护规则

- **一系统一文档，原地更新**：改玩法规则、数值或命令时直接修改对应 `docs/systems/*.md` 或 `docs/ideas/*.md`，**禁止再按日期新建开发/部署/审计流水账文件**。
- **只写现状与结论**：历史变更由 `git log` 记录，文档中不堆砌日期日志、调试过程或免责套话。
- 涉及美术预览素材统一放在 `docs/assets/`，所有 Markdown 统一使用半角 `/` 并保持本地链接有效。
