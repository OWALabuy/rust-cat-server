# 箱内与主背包一键整理

2026-09-28，服主确认箱子内部和玩家主背包都需要一键整理。解决玩家搜刮、建造后物品散布格位的问题，属于便利减负；不改变物品产出、成本或玩家权限范围。

## 分工与部署

- 保留现有 Quick Sort 1.8.11：负责背包与当前容器之间的放入/取出，不承担箱内排列。
- 新装免费 MIT 插件 [Sort Button 2.8.0](https://umod.org/plugins/sort-button)，原版源文件直接置于运行端 `carbon/plugins/SortButton.cs`，原安装记录的 SHA-256 不完整，当前文件完整哈希见下方整理核实；安装时没有改其源码。只在普通储物箱、对应箱子皮肤、储物桶及棺材开启按钮；工具柜、售货机、交通工具储物等其他 prefab 不在首批启用范围；活动箱若复用普通箱 prefab，仍可能出现按钮，需实机核验归属保护。保留所有权检查，只允许箱主及当前队友整理。运行配置为 `carbon/configs/SortButton.json`，版本模板为 `config-templates/sort-button/SortButton.json`，默认配置备份在 `carbon/backups/SortButton-default-20260928-190906.json`。默认组获得 `sortbutton.use`。
- 自研 `src/plugins/MainInventorySort.cs` 部署到 `carbon/plugins/MainInventorySort.cs`，默认组获得 `maininventorysort.use`。玩家输入 `/sortinv` 一次整理自己的主背包，按物品类别、短名、数量排列。只更改原有物品的格位，不合堆、不创建/删除物品，不移动到快捷栏、穿戴栏、大背包或箱子。若要一键触发，可在客户端 F1 设置按键绑定：`bind keyname "chat.say /sortinv"`，将 `keyname` 换成玩家自选按键。

## 验证状态与剩余验收

运行端 `c.plugins` 确认 Sort Button 2.8.0、Main Inventory Sort 0.1.0 与 Quick Sort 1.8.11 均加载，失败插件数为 0；`c.grant group default ...` 对两项权限均返回成功。已核对主背包插件只改原 `Item.position` 并通知物品/容器更新；源码与运行副本一致。

仍需普通玩家实机检查：木箱和大箱按钮是否与 Quick Sort UI 重叠，箱主/队友/非队友权限，箱内不同耐久或皮肤物品的合堆，满箱，箱子在整理过程中被关闭/销毁，主背包排序的格位与物品数量、皮肤、耐久、活动物品标识是否保持。特别是 Sort Button 上游整理时会先移出物品再放回，失败会尝试发到整理者背包，故首批只启用普通储物 prefab；复用普通箱 prefab 的活动容器需额外验收。加载成功不等于上述游戏内验收完成。

## 2026-10-04：整理核实与哈希补正

旧记录的哈希仅有 59 个十六进制字符，不能作为有效 SHA-256 校验值。当前运行 `SortButton.cs` 的完整 SHA-256 为 `c8fff9d49bc99118a711253acd428152c23bdc52c5547d25e7d71e5c1ba95ffd`，源码版本字段及加载列表均为 2.8.0；此值来自本次只读读取，不追溯证明安装当天文件完全相同。SortButton 配置与模板、MainInventorySort 源码与运行副本均一致。

MainInventorySort 对当前 Rust/Carbon DLL 离线编译通过；临时隔离程序直接执行实际插件源码，12 项检查覆盖权限拒绝、断线/死亡、缺失背包、原物品实例与数量/皮肤/耐久/来源保留、格位唯一、快捷栏/穿戴不变及重复整理。本轮未修改运行插件、配置、权限或玩家物品，仍保留上方游戏内待验项。
