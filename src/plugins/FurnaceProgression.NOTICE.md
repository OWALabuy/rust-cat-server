# FurnaceProgression 来源说明

本服独立实现的设施升级插件，未使用商业 Furnace Upgrades/Furnace Levels 的代码、UI 或素材。公开商品页仅用于选型调查。

使用 Rust/Unity、Carbon/uMod、Harmony 和 Newtonsoft.Json 的本地接口；没有随源码复制服务端程序集或第三方插件。RemoverTool 通过公开钩子适配，RestoreUponDeath 与 Backpacks 原生保留物品 `text`/`skin`；1.0.0 重写版已移除旧的 `RecordJournal`、`FrozenJournalCheckpoint`、`MapIdentity`、`RewardFrameBudget`、`AccountSnapshot` 嵌入模板，改用标准 Oxide 数据文件与按档隔离存储。
