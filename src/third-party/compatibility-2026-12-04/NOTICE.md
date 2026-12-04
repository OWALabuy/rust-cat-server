# Rust 十二月接口适配差异

这里只保存本服对已安装上游插件的最小差异，不新增完整上游源码副本。补丁基线和部署文件 SHA-256 见 `manifests/update-2026-12-04.json`，运行文件及原件备份不进 Git。应用补丁前须核对基线，不能对未知版本盲目套用。

- CopyPaste 4.3.1，作者 misticos，源自 [uMod](https://umod.org/plugins/copy-paste)，上游声明 MIT，版权归原作者。连接集合在新版原生 API 中为数组，两处边界从 Count 改为 Length；保留原有邻接遍历与空连接判定，不改变复制、生成、皮肤或 DLC 规则。
- NTeleportation 1.9.6，作者 nivex，源自 [uMod](https://umod.org/plugins/NTeleportation)。两处原有文件名工具调用补全 `Oxide.Core.Utility` 命名空间，避免新版全局 `Utility` 命名空间遮蔽。
- RemoverTool 4.3.48，作者 Reneb/Fuji/Arainrr/Tryhard，源自 [uMod](https://umod.org/plugins/remover-tool)。一处原有文件名工具调用作同样的限定，不改拆除权限、费用或返还规则。

各插件原作者与原许可保持，补丁不赋予完整上游作品新的分发许可。NTeleportation 和 RemoverTool 的完整上游源码与许可证不在此重新分发。

差异在仓库根目录按各文件头路径应用。上游 API 编译通过与实际游戏验收分开记录；普通玩家传送、拆除、复制/粘贴和突袭寻路仍需在更新启动后确认。
