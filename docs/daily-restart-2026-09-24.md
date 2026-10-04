# 猫服每天 05:00 重启

日期：2026-09-24。时区：awa 主机 Asia/Shanghai（UTC+8）。

## 目的与实现

- 每天 04:55、04:59、04:59:50 在游戏聊天中分别用中文和英文提醒玩家，05:00 重启。
- 04:59:53 通过 RCON 执行 `server.save`。保存命令失败时不触发重启，并在 systemd journal 记录错误。
- `rust-public-daily-restart.service` 的普通用户阶段负责提醒和保存；仅 `ExecStartPost` 以系统权限执行 `systemctl restart rust-public.service`。已有 `rust-public.service` 负责正常关闭和重新启动服务端，`TimeoutStopSec=120`。
- 使用 awa 主机已有的 `.rcon_local.py` 与 `public.env`；模板和脚本不含 RCON 凭据。Rust 内建 `global.restart` 和第三方 Smooth Restarter 可做倒计时，但进程重新拉起仍依赖服务管理；这里使用现有 systemd。
- 这解决定时释放进程内存及安排维护窗口，不代表已确认服务器存在严重内存泄漏。32 GB 机器同时运行 Rust 服务端和客户端仍可能再次 OOM。

## 文件

- `tools/daily-restart.py`：提醒、等待、保存；`--dry-run` 仅显示计划，不发 RCON 命令。
- `config-templates/systemd/rust-public-daily-restart.service`：一次性任务。
- `config-templates/systemd/rust-public-daily-restart.timer`：每天 04:55 触发；`Persistent=false`，错过时间不在开机后补做重启。

## 安装与验证

这两个 systemd 单元需要管理员安装到 `/etc/systemd/system/`：

```sh
cd /home/owalabuy/awa/rustserver
sudo install -m 0644 config-templates/systemd/rust-public-daily-restart.service /etc/systemd/system/
sudo install -m 0644 config-templates/systemd/rust-public-daily-restart.timer /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now rust-public-daily-restart.timer
systemctl list-timers rust-public-daily-restart.timer --all
python3 tools/daily-restart.py --dry-run
```

不要手动启动 `rust-public-daily-restart.service` 验证；它会在满足时间窗口时真实重启服务端。次日检查：

```sh
systemctl status rust-public.service rust-public-daily-restart.timer
journalctl -u rust-public-daily-restart.service -u rust-public.service --since 'today 04:50' --no-pager
```

如需停用：`sudo systemctl disable --now rust-public-daily-restart.timer`。停用不会改变正在运行的 Rust 服务端。

## 2026-10-04：整理时只读核实

运行端两个 systemd 单元与上述模板逐字一致；定时器已启用，状态为 `active/waiting`。最近一次触发为 2026-10-04 04:55（Asia/Shanghai），一次性服务于 05:00 退出，`Result=success`、`ExecMainStatus=0`；下一次计划触发为 2026-10-05 04:55。这是系统任务执行结果，不代替重启后玩家进服、存档完整性或中英提醒的客户端验收。本轮只运行脚本 `--dry-run`、单元静态检查及状态读取，没有手动触发重启任务。
