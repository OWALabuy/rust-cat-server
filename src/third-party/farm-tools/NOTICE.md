# Farm Tools 本服适配

上游作者 Clearshot；版本 1.2.3；来源 https://umod.org/plugins/farm-tools ，下载 https://umod.org/plugins/FarmTools.cs 。上游发布页声明 MIT，原下载 SHA-256：`3468f56a803743752e1221fd6ac25f13b50325238c82d936ded187b97a286ce8`。

2026-09-22 本地修改：批量操作及基因读取限制实体主人或原生队友，要求建造权限；单株克隆同样检查；批量种植只接受手持 seed./clone. 物品，并补齐 deployable/male socket 空值检查。未实现自动光环。未改变上游作者和版本标签，通过部署哈希区分本地版本。

权限检查属于命令入口约束，成熟度与最终收获沿用游戏逻辑。实际双账号交互验收另记安装文档。

2026-10-12 文案整改：聊天帮助只列常用操作，按键绑定说明改用 `/farmtools bind` 查看；继续按原权限筛选帮助项。仅修改仓库源码与语言模板，未部署。历史源码的 `GrowableEntity.TakeClones` 与本轮本机 DLL 不兼容，未借文案任务修改采集行为。

本服语言适配将俄语与中文地区码归一，语言包见 [ru/FarmTools.json](../../../config-templates/pve-essentials/lang/ru/FarmTools.json)。

## MIT License

Farm Tools — Clearshot

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
