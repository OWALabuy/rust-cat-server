# FurnaceProgression 来源说明

本服独立实现的设施升级插件，未使用商业 Furnace Upgrades/Furnace Levels 的代码、UI 或素材。公开商品页仅用于选型调查。

使用 Rust/Unity、Carbon/uMod、Harmony 和 Newtonsoft.Json 的本地接口；没有随源码复制服务端程序集或第三方插件。RemoverTool、RestoreUponDeath 和 Backpacks 通过当前安装版本的运行接口适配，不新增上游源码副本。

按本仓库约定嵌入现有 `src/shared/RecordJournal.cs`、`FrozenJournalCheckpoint.cs`、`MapIdentity.cs`、`RewardFrameBudget.cs`、`AccountSnapshot.cs`，来源声明保留在生成块中。用 `python3 tools/sync-furnace-progression.py` 同步；本插件与其他插件使用相同的主线程工作槽，不另造独立预算。
