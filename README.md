![CatServer PVE Banner](docs/assets/server-list/header.png)

<p align="center">
  <strong>English</strong> |
  <a href="README.zh-CN.md">简体中文</a> |
  <a href="README.ru.md">Русский</a>
</p>

# CatServer PVE

> **"Friendly PVE" — true for players, misleading for NPCs.**

Open-source gameplay design, 31 custom Rust **Carbon** plugins, sanitized config templates, and operations handbook for **CatServer PVE** (**小猫咪 PVE**) — a cozy, zero-P2W, Linux-friendly Rust PVE community server blending cozy farming with Orwellian *1984* Four Ministries satire.

---

## Join the Server

| Item | Details |
| --- | --- |
| Server Name | `[EN/CN/RU] CatServer 小猫咪 PVE\|Linux\|KeepInv/Skills/NoP2W` |
| Core Rules | Pure PVE, Keep Inventory on Death, 30% Building Upkeep, Zero P2W, EN / ZH / RU UI & messages, Linux Friendly (`SelectiveEAC`) |
| Wipe Schedule | Biweekly Map Wipe · Blueprints Kept |
| Capacity | Cozy 10-slot community server |
| Community | QQ Group: `957294766` |

---

## Custom Plugins (31)

All original plugins live in [src/plugins/](src/plugins/) with externalized JSON configs in [config-templates/](config-templates/) and trilingual (`en` / `zh-CN` / `ru`) player localization.

### World & Public Events
- [EventCore.cs](src/plugins/EventCore.cs) — Shared ownership protection, map markers, loot guards, and lifecycle helpers for world events.
- [OilRigWaves.cs](src/plugins/OilRigWaves.cs) — 4-tier custom Oil Rig wave challenges unlocked by tiered cards.
- [ConvoyEvent.cs](src/plugins/ConvoyEvent.cs) & [ArmoredTrainEvent.cs](src/plugins/ArmoredTrainEvent.cs) — 4-tier roaming road convoy and surface armored train encounters.
- [DomeEvent.cs](src/plugins/DomeEvent.cs) — Multi-wave Dome assault/defense event with custom crates.
- [MeteorShower.cs](src/plugins/MeteorShower.cs) — Falling giant meteor nodes with timed loot crates and C4 durability refund tickets.
- [KittyRaidExtensions.cs](src/plugins/KittyRaidExtensions.cs) — 5-tier (Easy / Normal / Hard / Expert / Nightmare) private paid raidable bases and public auto-refill raids over `RaidableBases` (`GPL-3.0-or-later`).

### Summonable Boss Challenges
- [HeliChallenge.cs](src/plugins/HeliChallenge.cs) & [TankChallenge.cs](src/plugins/TankChallenge.cs) — 4-tier summonable Patrol Helicopter and Bradley APC boss fights with player-owned loot protection.

### Alchemy, RPG & Production Progression
- [ZaoPills.cs](src/plugins/ZaoPills.cs) — Custom alchemy & live organ harvesting ("Chemical Bliss"): personal daylight, underwater breathing, max-HP pills, weapon-repairing 502 Superglue, healing cigarettes, cooldown-free respawns, and more.
- [CatExperience.cs](src/plugins/CatExperience.cs) — Persistent 60-level cross-wipe XP account with daily 1:1 Cat Coin-to-XP exchange.
- [CatSkillTree.cs](src/plugins/CatSkillTree.cs) — 3-branch, 18-node skill tree (Ministry of Plenty / Peace / Truth) with automatic free respec each wipe.
- [M249Forge.cs](src/plugins/M249Forge.cs) — 10-tier M249 weapon forging progression.
- [FurnaceProgression.cs](src/plugins/FurnaceProgression.cs) — 27-tier furnace smelting upgrade tree.
- [PlantLink.cs](src/plugins/PlantLink.cs) — Zero-Harmony same-floor planting, same-species harvesting/clearing, and same-gene cloning (`/plink`).

### Economy, Privileges & Facility Life
- [CatPrivileges.cs](src/plugins/CatPrivileges.cs) — Zero-P2W Cat Coin privilege bureau (`/vip`) with single-wipe rentals and permanent cross-wipe buyouts: multi-shot rocket launchers, `/rec`, `/rep`, instant craft, fuel-free vehicles, 2/3-page backpacks, teleport upgrades, whole-base workbench, wire-free decor lighting, and noble titles.
- [CatOrders.cs](src/plugins/CatOrders.cs) — Ministry of Plenty 3-tier farming combo orders, daily progress milestone raffles, and a daily 1-Cat Coin canteen leftover box (`/order`).
- [VictoryPlaza.cs](src/plugins/VictoryPlaza.cs) — Auto-placed Brutalist Great Cat Monolith with zero-dependency posters and an exclusive flower-offering altar (single or triple flowers for XP, loot, and fireworks).
- [RoamingBoss.cs](src/plugins/RoamingBoss.cs) — Persistent roaming mountain melee boss ("Kun" in a chicken suit & nest hat: 10,000 HP, zero regen, 5 telegraphed skills, a 50%-HP minion wave, protected corpse backpack with Giant Blue Pill).
- [CatFacilityFlavor.cs](src/plugins/CatFacilityFlavor.cs) — *1984*-themed Four Ministries broadcasts, sarcastic NPC death notices, and geek terminal flavor.

### Daily, UI & QoL
- [ServerMenu.cs](src/plugins/ServerMenu.cs) — Unified trilingual `/menu` hub and player Cat Coin transfers.
- [DailyRewards.cs](src/plugins/DailyRewards.cs) — Active-playtime check-in rewards, lucky draws, and timed event hub (`/daily`).
- [WipeTitles.cs](src/plugins/WipeTitles.cs) — 12 seasonal wipe leaderboard titles, history archive, and server-wide playtime tracker (`/stats`).
- [PortableMini.cs](src/plugins/PortableMini.cs) — Summonable personal Minicopter (`/mini`).
- [TcBatchUpgrade.cs](src/plugins/TcBatchUpgrade.cs) — Batch base upgrading via Tool Cupboard.
- [ShopRecycling.cs](src/plugins/ShopRecycling.cs), [MainInventorySort.cs](src/plugins/MainInventorySort.cs), [ServerItemIcons.cs](src/plugins/ServerItemIcons.cs), [PublicUtilities.cs](src/plugins/PublicUtilities.cs), [NightGather.cs](src/plugins/NightGather.cs), [NightVote.cs](src/plugins/NightVote.cs), [GuessNumber.cs](src/plugins/GuessNumber.cs) — One-click bag sell/recycle, inventory sorting, custom item icons, public water/power maintenance, 5x night gather, skip-night vote, and chat mini-game.

---

## Repository Layout & Documentation

*Note: Living design and operations documents under `docs/` are maintained in Chinese.*

- Server overview & roadmap: [docs/overview.md](docs/overview.md)
- Development, compilation & deployment guide: [docs/ops/repository.md](docs/ops/repository.md)
- Biweekly wipe checklist: [docs/ops/wipe-guide.md](docs/ops/wipe-guide.md)
- Engineering & collaboration standards: [AGENTS.md](AGENTS.md)

| Path | Description |
| --- | --- |
| `docs/overview.md` | Server vision, live systems index, and roadmap |
| `docs/systems/` | Living specs for all live systems (rules, numbers, commands) |
| `docs/ideas/` | Upcoming feature proposals and theme copy library |
| `docs/ops/` | Baseline setup, wipe guide, and repository workflow |
| `docs/assets/` | Server banner, custom item icons, and UI previews |
| `src/plugins/` | Original self-authored Carbon plugins |
| `src/third-party/` | Modified third-party plugins with upstream licenses & `NOTICE.md` (see [src/README.md](src/README.md)) |
| `config-templates/` | Sanitized JSON/cfg templates without secrets or player data |
| `manifests/` | Server update and file hash manifests |
| `tools/` | Offline real-DLL compiler, repo boundary checker, icon & config scripts |
| `start-public*.sh` | Server launch scripts (require local untracked `public.env`) |

---

## Local Checks

Runtime directories (`carbon/`, `server/`, `backups/`, `logs/`), credentials, player data, and server binaries are excluded via `.gitignore`.

Before committing:

```sh
python3 tools/check-repo.py
git status --short
```

---

## License

- **Original code, documentation, templates, and tools** in this repository are licensed under the **MIT License** — see [LICENSE](LICENSE). Other Rust server owners and Carbon developers are welcome to use, study, and adapt them.
- **Exceptions & third-party code**: Files that declare a different license header (such as [src/plugins/KittyRaidExtensions.cs](src/plugins/KittyRaidExtensions.cs) under `GPL-3.0-or-later`), files with accompanying `.NOTICE.md` notices, and modified third-party plugins under [src/third-party/](src/third-party/) retain their respective upstream licenses and attributions (see [src/README.md](src/README.md)).
