# 2026年11月6日清档与服务端更新

服主要求清地图、猫币和蓝图，并更新服务端，随后追加随机更换地图种子。新种子为 `1264853808`，地图大小保持4250；原种子为 `1262384793`。

## 停服备份与清档

- 操作前确认 `rust-public.service` 和 `rust-public-daily-restart.timer` 均为 `inactive`，RustDedicated 无残留进程。服务由服主预先关闭，本次未执行在线保存命令。
- 停服备份位于 `backups/wipe-update-20261106-072933/offline-backup/`，包含 `server/public/`、完整 `carbon/`、`cfg/`、两份启动脚本及旧 Steam 安装清单。2036个普通文件逐文件校验 SHA-256 一致，符号链接按链接保留。备份含玩家数据和真实配置，不进 Git，仍位于同盘。
- 将7个旧地图及蓝图数据库/配套文件移至同目录的 `archived-world-and-blueprints/`，操作后运行目录没有旧地图或蓝图数据库。
- Economics 初始余额为0。先核对文件与停服备份一致，再以临时文件原子替换 `Balances` 为空的账户文件；本次为停服清币，未执行在线 `ecowipe`。运行插件未发现其他 `OnEconomicsDataWiped` 接收实现。
- 两份启动脚本已同步新种子。其他插件数据、运行源码、配置、权限及以后换档自动清币开关保持。每日奖励的待领权益仍保留，不等于清除所有跨档权益。

## 更新准备

Rust 使用 SteamCMD 匿名更新 App 258550，在备份目录下新建独立 `staged-server/`，复用上次准备的原版文件后下载并校验。本次 SteamCMD 退出码0，报告 fully installed，安装清单 StateFlags 为4，build ID 从 `26139947` 更新至 `26431843`。没有直接对运行目录执行 Steam 更新。

Carbon 使用[官方 production Linux 包](https://github.com/CarbonCommunity/Carbon/releases/tag/production_build)，按[官方版本说明](https://carbonmod.gg/owners/getting-started)选择正式版本。GitHub 资产更新时间为 `2026-11-05T18:34:42Z`，包 SHA-256 为 `5c9c5f80904516732b15324badba921622f3c8f5b77e3cfe120d8c16489aa795`。解压前检查绝对路径、上级路径与链接；框架安装范围限定为托管程序集、原生库、环境脚本和根目录加载文件，不覆盖插件、配置或数据。

## 安装与验证状态

更新安装器已做 Python 语法检查。安装时逐文件比较原版游戏及框架的新旧哈希，生成固定清单；逐文件备份待替换旧程序，核对运行插件/配置基线，在服务停止且无进程时才替换文件。每个文件使用临时文件替换并校验结果，一次性标记用于阻止中断后盲目重跑。

367个游戏和框架文件已替换，总计5,136,550,472字节，每个文件替换后哈希均与准备清单一致；旧程序留在 `binary-backup/`。安装后复核运行插件、配置、语言、扩展和模块文件与停服基线一致；旧地图和蓝图数据库均不存在，Economics 账户为空，两份启动脚本通过 `bash -n`。

服主已启动原有 systemd 服务及每日重启定时器，当前进程无自动异常重启。启动日志确认 Rust `137/2636.290.1`、Carbon `2.0.264.0`，以新种子 `1264853808`、4250大小生成地图。尚未取得 `Server startup complete`；日志开始监听 RCON 不等于地图和插件初始化完成。

## 更新后的插件兼容恢复

首次编译发现9个插件使用旧接口：Backpacks、CopyPaste、ImageLibrary、ConvoyEvent、FurnaceProgression、OilRigWaves、PortableMini、RaidableBases、ZaoPills。旧报错保留在启动日志，需以修复后的实际插件清单判断当前状态。

- Backpacks 更新至 uMod 原版3.17.9、CopyPaste 更新至原版4.3.1、ImageLibrary 更新至原版2.0.69；来源与部署哈希见[清单](../manifests/update-2026-11-06.json)。CopyPaste 和 ImageLibrary 没有本服代码改动，不新增源码副本；Backpacks 沿用已有源码目录与 MIT 声明。ImageLibrary 上游自动将配置 `Version.Patch` 更新，其他配置字段与停服备份一致。
- 自研车队、熔炉、油井和飞机的物品移动入口改用新版公开 `PlayerInventory.GetBaseEntity()` 获取所属玩家，保留原有空玩家拒绝、归属和权限判断。未部署的 OilRigLootHookBridge 同步源码接口，未因此新增运行插件。
- ZaoPills 从开发片段重新生成：背包快照补丁使用相同的所属玩家接口，本地图标存储使用 `StoreByCrc`，保持 CUI 的 CRC 引用方式。未修改药效、时长、价格或奖励。
- RaidableBases 保留本服桥接，仅按 GPL 上游3.2.4局部复用树/藤蔓恢复类和新版 SAM 目标列表位置，记录来源，不整体替换核心。树恢复保留实际存活附属物及原生成数组/概率，不通过删除附属物逻辑绕过编译。

车队、油井、飞机、熔炉、ZaoPills 均通过本机完整插件 API 编译，0错误；熔炉169项生产逻辑/真实文件检查及7项原生冶炼/物品时钟契约、飞机14项燃料归属、树恢复9项生产方法替身、油井7项实际 Carbon 钩子契约通过。替身不证明实际 Unity 生成、磁盘延迟或线上帧耗时。所有运行替换先与本轮停服源码基线比较，旧源码留在备份；没有从其他任务未提交内容覆盖运行端。

日志已确认 Backpacks、车队、CopyPaste、熔炉、ImageLibrary、OilRigWaves、PortableMini 和 ZaoPills 修复后加载。RaidableBases 再次编译暴露旧单蜂巢字段，已补齐上游 `HandleHiveAt` 集合接口，并将生产恢复替身扩充至15项，覆盖关联多蜂巢的清理/恢复、无关蜂巢保留、空列表和失效引用。其后已实际加载核心并完成选点初始化；此前 `c.plugins` 失败数为0时核心尚未加载，故保留逐插件与依赖回读验证，不能只看失败数量。

## 回收存档回执协议适配

新原生模块 MVID 为 `1e62a074-0b72-46e8-bf05-a71e227d554d`。完整 resolved IL 比对发现：存档迭代器从 `<Save>d__24` 改名为 `<Save>d__26`，规范化该类名后完整指令、局部变量与异常区间不变；头部增加原生事件剩余时间并写入版本290；实体写入增加 `CanUseSaveCache` 与共享 `UncachedSaveBuffer` 分支，记录长度、原始 payload、成功条数、完整 SaveBuffer 到 `.new` 和最终文件的写入顺序仍保持。新缓存失效链调用 `InvalidateSaveCache`，两类缓存都先清长度/位置再归还池并置空；非缓存分支使用相同 forDisk 序列化。

ShopRecycling 仅增加精确新模块、迭代器与三方法完整 resolved 控制流指纹的对应组合，旧组合保留，未知模块/改变方法体继续拒绝。新指纹依次为 `oR6uFDQturoxQHo/eUvQIeRbNpToO7UR/wdPaMHEN+o=`、`Lh/2dM0mabqVWdJn3RRACdVewr6zP7vKUjhE1u50dlE=`、`jgkWd2szQaXyNKXqy9w/OJm6cpp5Kdpg8IPLue+qmYo=`。当前 Carbon Harmony 模块 `d1169573-e7a6-4e79-b0bd-5ac5e113d774` 的两项 fault 边界方法与旧已审模块的完整 resolved 方法体一致，局部纠正仍仅在线程内同步重建期间生效并移除。

61项实际 Mono/Harmony/生产观察器安装卸载/protobuf、37项新版原生缓存与完整存档契约、94项回收行为及344项真实文件/实物托管和银行验证通过，完整插件编译0错误后部署。未改扣费/发物/回执的保存顺序、限额、价格、`Flush(true)`、最终文件哈希或每帧预算；未通过删回执或放宽未知补丁来兼容新版。Zao 关停观察器源码与既有已审 SHA-256 一致，未修改其载荷格式。

## 首次启动后的实际检查

- 已出现 `Server startup complete`、`SteamServer Connected`，RCON 回读新协议 `2636.290.1`、新存档创建时间 `2026-11-05T23:54:35Z`；对应北京时间11月6日07:54:35。在线/加入/排队人数均0，导航完成后一次回读56 FPS，不作为长期性能测量。
- TruePVE、PreventLooting、ZoneManager 均已加载。两个油井均 bound/mapMatches，bindingError 为空，persistenceFault=false；大铁球绑定当前唯一原生 Dome，布局/保护/账本均就绪；列车 ready。保留现有 testing/unverified 标志，不把点位绑定写成活动全面验收。
- 称号 ready 且档身份匹配；M249Forge 与 Zao 各模块就绪；FurnaceProgression 按日志要求在原生地图初始化后重载，现为 ready/currentMap=true、storageFailed=false。回收 ready/healthy、bankObserver/bankProtocol=true、bankPatches=reviewed。
- ImageLibrary 外部皮肤元数据请求出现连接重置和回调异常；本服图片导入已成功。ServerItemIcons 重读后12/12、Zao图标30/30，客户端显示待验。该次图标刷新诊断最大287.28ms，不能以图标数量证明启动扫描的帧片达标。
- `CanHackCrate` 实际回读 `CarbonState=Success Installed=True`，无需旧 shim。新地图文件为 `proceduralmap.4250.1264853808.290.*`，新蓝图数据库为 `player.blueprints.19.db`，Economics 仍为空；在线数据库加锁，未绕锁查询玩家蓝图内容。
- 地表导航159201/159201瓦片和两座油井导航已完整生成。重启前执行 `server.save`，日志确认保存80050实体及导航并 `Saving complete`，新 `.sav` 已存在。

RaidableBases 后续完成加载，编译5760ms，初始化约132秒，4250地图网格初始化约94.7秒，100%选点2130处。因此撤回额外完整重启请求，服主确认未重启；PID保持首次启动进程，未再次清档。最终确认所有正式插件已加载，失败插件0；一次回读86 FPS、在线0人。内网及公网 `owalabuy.tech:28016` 的 A2S_INFO 均返回正确服名、Procedural Map 和版本2636。每日重启定时器 active/waiting，服务无异常自动重启；10份本次插件部署哈希全部匹配清单。

## 仍待处理与验收

- 突袭核心与三档奖池检查已通过，但四份模板均提示 CopyPaste 等待 Steam 定义，当前不能生成基地。实际诊断确认 `Rust.Platform.Steam.SteamPlatform.ItemDefinitions` 与旧 `SteamInventory.Definitions` 均为0；触发原生 `RefreshItemDefinitions` 后仍为空，不能认定接口迁移是阻塞根因。尝试的 CopyPaste 平台读取适配已撤回，恢复与官方4.3.1原件逐字节一致，不跳过 DLC/付费皮肤检查，不用空定义放行。临时服务器专用诊断已卸载，开发与运行目录源文件均移除；Carbon 清单保留1条已卸载诊断的元数据，正式插件无卸载项。
- BetterLoot 报告新版不存在 `basicblueprintfragment` 和 `advancedblueprintfragment`，相应旧条目无法生成；本轮没有擅自替换物品、改价或改其他奖池，需后续整理旧碎片的掉落与经济入口。
- ImageLibrary 外部皮肤元数据请求失败仍待核，当前本服12/12活动图标及30/30药品图标已恢复。普通玩家蓝图重置、背包图片物品往返、活动箱保护和完整玩法验收未由服务加载或查询代替。

## 11月7日回收重启误判修复

玩家报告商店不能回收。实际 `recycling.status` 为 ready/healthy=false，启动日志报 `Unresolved previous-world credit`。账本 Map 为 `2026-11-05T23:54:35.3931320Z`，重启后原生时间为 `2026-11-05T23:54:35.0000000Z`；称号保留的旧时间、当前原生回读、种子/大小及 M249Forge 当前完整档身份共同确认仍为同一存档。原实现按完整时间字符串判断换档，因 Rust 将创建时间持久化到整数秒，误将同档回执当作跨档待核，关闭了全服回收。

本次属于基础保护与成长经济/QoL能力恢复：ShopRecycling 0.3.7 增加完整 Scope，复用 `src/shared/MapIdentity.cs`，包含清档标识、创建时间、种子和大小。仅启动时比较同档身份并重绑原生时间的小数秒；运行中恢复、托管、完整存档证明和退休检查保持当前原始身份严格相等，覆盖同种子新档、换清档标识及 UID 复用。旧无 Scope 的账本仅在创建时间完全相等时自动补绑定；含回执且时间不等的旧账仍需人工核对，不能自动把任何同秒旧账迁入当前地图。`tools/sync-map-identity.py` 已纳入回收插件，未新增一套身份工具。

日记账逐帧校验通过：222帧、最后序号222，回放后28笔交易均为 Done，其中9笔保留物品托管回执，无 Crediting/Review。修复前将回收账本、日记账、配套文件、运行源码/配置和称号存证备份至忽略目录 `backups/recycling-map-fix-20261107-132647/`，逐文件校验哈希。回收本已关闭且无待执行交易，卸载后复核三份关键文件与备份一致，才对已核实旧账执行一次性 Map/Scope 绑定；Epoch、Sequence、快照 Transactions 与全部 journal 原始字节保持。没有删除回执、清空账本、补发猫币、修改价格/奖池/权限或重启服务。

技术验证：完整本机 Rust/Carbon DLL 编译0错误；26项新增生产启动/实时身份与真实文件检查、94项回收行为、344项真实文件/托管与银行、69项队列恢复（本轮跳过未改动的10万历史压力场景）、6项真实检查点/写盘失败检查均通过。覆盖首次小数秒到冷启动整秒、重复重载、不同清档标识/种子/大小、同秒运行中变更、坏身份、旧账人工绑定、拒绝时原件逐字节保留及不重复到账。

运行源码先与备份基线核对后部署0.3.7。已确认 ready/healthy=true、pending=0、bankObserver/bankProtocol=true、bankPatches=reviewed，在线玩家回收按钮恢复。按原有冷恢复完成19笔纯回执整理，保留9笔物品回执；原恢复实现进行一次物品索引扫描，19346次访问，最大恢复回调24.79ms、准备10.09ms，未以测试数量或本次启动测量宣称完整性能审计完成。已请求玩家验证实际回收与到账，当前技术恢复不等于普通玩家交易验收。
