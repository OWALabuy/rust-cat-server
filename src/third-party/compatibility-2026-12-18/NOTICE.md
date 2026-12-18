# Rust 2638 接口适配差异

这里只保存本服对已安装上游插件的最小差异，不新增完整上游源码副本。补丁基线和部署文件 SHA-256 见 `manifests/update-2026-12-18.json`，运行文件不进 Git。应用补丁前须核对基线，不能对未知版本盲目套用。

- CopyPaste 4.3.1，作者 misticos，源自 [uMod](https://umod.org/plugins/copy-paste)，上游声明 MIT，版权归原作者。Rust 协议 `2638` 将 `BuildingBlock.customColour` / `SetCustomColour(uint)` 更名为 `BuildingBlock.colorId` / `SetColorId(uint)`；补丁仅替换这 3 处原生成员调用，保留复制数据 JSON 中的 `"customColour"` 键名以兼容既有建筑存档，不改变复制、生成、皮肤或 DLC 规则。

原作者与原许可保持不变，补丁不赋予完整上游作品新的分发许可。差异在仓库根目录按文件头路径应用。
