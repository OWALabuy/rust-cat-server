![CatServer PVE Banner](docs/assets/server-list/header.png)

# CatServer 小猫咪 PVE

> **"Friendly PVE" — true for players, misleading for NPCs.**
> **«Мирный PVE» — правда для жителей. Для NPC — дезинформация.**
> **“这里的玩家都很友善”——对玩家成立，对 NPC 属于误导性宣传。**

Open-source gameplay design, custom Rust **Carbon** plugins, config templates, and operations handbook for **CatServer 小猫咪 PVE** — a cozy, zero-P2W, Linux-friendly Rust PVE community server.

本仓库公开维护“小猫咪 PVE”Rust Carbon 服务器的全部核心策划、自研插件源码、必要的第三方插件适配、配置模板与运维手册。

---

## Join the Server / 进服信息

| Item / 项目 | Details / 说明 |
| --- | --- |
| Server Name / 服务器名 | `[EN/CN] CatServer 小猫咪 PVE \| Linux \| KeepInv/Skills/NoP2W` |
| Core Rules / 核心规则 | Pure PVE, Keep Inventory on Death, Zero P2W, EN/ZH/RU interface templates, Linux Friendly (`SelectiveEAC`) |
| Wipe Schedule / 清档周期 | Biweekly Map Wipe · Keep BPs（半月清图 · 保留蓝图） |
| Capacity / 规模 | Cozy 10-slot community server（10 人温馨公益小窝） |
| Community / 玩家群 | QQ Group: `957294766` |

---

## Custom Plugins / 自研插件一览

All original plugins live in [src/plugins/](src/plugins/) with externalized JSON configs in [config-templates/](config-templates/) and EN/ZH/RU player messages.

### World & Public Events / 世界与公共活动
- [EventCore.cs](src/plugins/EventCore.cs) — Shared ownership protection, map markers, loot guards, and lifecycle helpers for world events.
- [OilRigWaves.cs](src/plugins/OilRigWaves.cs) — 4-tier custom Oil Rig wave challenges unlocked by tiered cards.
- [ConvoyEvent.cs](src/plugins/ConvoyEvent.cs) & [ArmoredTrainEvent.cs](src/plugins/ArmoredTrainEvent.cs) — 4-tier roaming road convoy and surface armored train encounters.
- [DomeEvent.cs](src/plugins/DomeEvent.cs) — Multi-wave Dome defense/assault event with custom crates.
- [MeteorShower.cs](src/plugins/MeteorShower.cs) — Falling giant meteor nodes with timed loot crates and C4 durability refund tickets.
- [KittyRaidExtensions.cs](src/plugins/KittyRaidExtensions.cs) — Private paid raidable bases and public auto-refill raids over `RaidableBases` (`GPL-3.0-or-later`).

### Summonable Challenges / 玩家召唤挑战
- [HeliChallenge.cs](src/plugins/HeliChallenge.cs) & [TankChallenge.cs](src/plugins/TankChallenge.cs) — 4-tier summonable Patrol Helicopter and Bradley APC boss fights with player-owned loot protection.

### Alchemy & Progression / 制药与生产成长
- [ZaoPills.cs](src/plugins/ZaoPills.cs) — Custom alchemy & organ harvesting ("吃枣药丸 / Chemical Bliss"): personal day vision, underwater breathing, max-HP pills, self-repairing glue, healing cigarettes, cooldown-free respawns, and more.
- [M249Forge.cs](src/plugins/M249Forge.cs) — 10-tier M249 weapon forging progression.
- [FurnaceProgression.cs](src/plugins/FurnaceProgression.cs) — 27-tier furnace smelting upgrade tree.
- [PlantLink.cs](src/plugins/PlantLink.cs) — Same-floor planting, harvesting, dead-crop cleanup, and cloning (`/plink`, `/paura`).

### Daily, UI & QoL / 日常活动与便捷功能
- [ServerMenu.cs](src/plugins/ServerMenu.cs) — Unified trilingual `/menu` hub & player coin transfers.
- [DailyRewards.cs](src/plugins/DailyRewards.cs) — Real-online-time check-in rewards, draws, and timed event hub (`/daily`).
- [WipeTitles.cs](src/plugins/WipeTitles.cs) — 12 seasonal wipe leaderboard titles, history archive, and full-server wipe/all-time playtime panel (`/stats`).
- [PortableMini.cs](src/plugins/PortableMini.cs) — Summonable personal Minicopter (`/mini`).
- [TcBatchUpgrade.cs](src/plugins/TcBatchUpgrade.cs) — Batch base upgrading via Tool Cupboard.
- [ShopRecycling.cs](src/plugins/ShopRecycling.cs), [MainInventorySort.cs](src/plugins/MainInventorySort.cs), [ServerItemIcons.cs](src/plugins/ServerItemIcons.cs), [PublicUtilities.cs](src/plugins/PublicUtilities.cs), [NightGather.cs](src/plugins/NightGather.cs), [NightVote.cs](src/plugins/NightVote.cs), [GuessNumber.cs](src/plugins/GuessNumber.cs) — One-click bag sell/recycle, inventory sort, custom item icons, public water/power maintenance, 5x night gather, skip-night vote, and chat mini-game.

---

## Documentation & Layout / 文档导航与目录结构

- Full server overview & roadmap / 全服玩法现状与待办：[docs/overview.md](docs/overview.md)
- Development, compilation & deployment / 开发、编译与部署规范：[docs/ops/repository.md](docs/ops/repository.md)
- Biweekly wipe checklist / 清档步骤与保留数据清单：[docs/ops/wipe-guide.md](docs/ops/wipe-guide.md)
- Engineering & collaboration rules / 协作与代码规范：[AGENTS.md](AGENTS.md)

| Path / 路径 | Description / 内容 |
| --- | --- |
| `docs/overview.md` | Server vision, live systems index, and roadmap / 全服定位、已上线系统与待办 |
| `docs/systems/` | Living docs for all live systems / 已上线核心系统的现行规则、数值与命令 |
| `docs/ideas/` | Upcoming feature proposals & copy library / 未开发玩法策划与反差文案库 |
| `docs/ops/` | Baseline setup, wipe guide, and repo workflow / 配置基线、清档与运维手册 |
| `docs/assets/` | Server banner, custom item icons, and UI previews / 横幅、图标与素材 |
| `src/plugins/` | Original self-authored Carbon plugins / 自研 Carbon 插件源码 |
| `src/third-party/` | Modified third-party plugins with upstream licenses & `NOTICE.md` (see [src/README.md](src/README.md)) |
| `config-templates/` | Sanitized JSON/cfg templates without secrets or player data / 配置示例模板 |
| `manifests/` | Server update and file hash manifests / 版本与哈希清单 |
| `tools/` | Offline real-DLL compiler, repo boundary checker, icon & config scripts / 编译与校验工具 |
| `start-public*.sh` | Server launch scripts (require local untracked `public.env`) / 启动脚本 |

---

## Local Checks / 本地验证

Runtime directories (`carbon/`, `server/`, `backups/`, `logs/`), credentials, player data, and server binaries are excluded via `.gitignore`.

Before committing:

```sh
python3 tools/check-repo.py
git status --short
```

---

## License / 开源许可

- **Original code, documentation, templates, and tools** in this repository are licensed under the **MIT License** — see [LICENSE](LICENSE). Other Rust server owners and Carbon developers are welcome to use, study, and adapt them.
- **Exceptions & third-party code**: Files that declare a different license header (such as [src/plugins/KittyRaidExtensions.cs](src/plugins/KittyRaidExtensions.cs) under `GPL-3.0-or-later`), files with accompanying `.NOTICE.md` notices, and modified third-party plugins under [src/third-party/](src/third-party/) retain their respective upstream licenses and attributions (see [src/README.md](src/README.md)).
