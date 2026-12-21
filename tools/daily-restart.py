#!/usr/bin/env python3
"""Warn players and save the world before the 05:00 Asia/Shanghai restart."""

from __future__ import annotations

import datetime as dt
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path("/home/owalabuy/awa/rustserver")
RCON = ROOT / ".rcon_local.py"
TIME_ZONE = dt.timezone(dt.timedelta(hours=8))
WARNINGS = (
    (300, "【猫服】服务器将在 5 分钟后重启，请尽快保存进度。",
     "[CatServer] Server restart in 5 minutes. Please finish what you are doing.",
     "[CatServer] Перезапуск сервера через 5 минут. Завершите текущие дела."),
    (60, "【猫服】服务器将在 1 分钟后重启。",
     "[CatServer] Server restart in 1 minute.",
     "[CatServer] Перезапуск сервера через 1 минуту."),
    (10, "【猫服】服务器将在 10 秒后重启。",
     "[CatServer] Server restart in 10 seconds.",
     "[CatServer] Перезапуск сервера через 10 секунд."),
)


def rcon(*commands: str) -> None:
    result = subprocess.run(
        [sys.executable, str(RCON), *commands],
        cwd=ROOT,
        text=True,
        capture_output=True,
        timeout=30,
        check=False,
    )
    if result.returncode:
        raise RuntimeError(f"RCON failed ({result.returncode}): {result.stderr.strip()}")
    print(result.stdout.strip(), flush=True)


def wait_until(target: dt.datetime) -> None:
    seconds = (target - dt.datetime.now(TIME_ZONE)).total_seconds()
    if seconds > 0:
        time.sleep(seconds)


def main() -> int:
    now = dt.datetime.now(TIME_ZONE)
    restart_at = now.replace(hour=5, minute=0, second=0, microsecond=0)
    if "--dry-run" in sys.argv:
        next_restart = restart_at if now < restart_at else restart_at + dt.timedelta(days=1)
        print(f"Scheduled restart: {next_restart.isoformat()}")
        print(f"RCON helper present: {RCON.is_file()}")
        return 0
    if now < restart_at - dt.timedelta(minutes=6) or now > restart_at:
        print("Outside the 04:54–05:00 restart window; skipping.", flush=True)
        return 1

    for seconds_before, zh, en, ru in WARNINGS:
        warning_at = restart_at - dt.timedelta(seconds=seconds_before)
        wait_until(warning_at)
        if dt.datetime.now(TIME_ZONE) < restart_at:
            try:
                warnings = (zh, en, ru) if "--include-ru" in sys.argv else (zh, en)
                rcon(*(f"global.say {message}" for message in warnings))
            except (OSError, RuntimeError, subprocess.TimeoutExpired) as exc:
                print(f"Warning failed: {exc}", file=sys.stderr, flush=True)

    wait_until(restart_at - dt.timedelta(seconds=7))
    try:
        rcon("server.save")
    except (OSError, RuntimeError, subprocess.TimeoutExpired) as exc:
        print(f"Save failed; restart cancelled: {exc}", file=sys.stderr, flush=True)
        return 1

    wait_until(restart_at)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
