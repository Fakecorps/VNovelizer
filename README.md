# VNovelizer

用 Excel 写剧情，在 Unity 中为每行台词编排演出。VNovelizer 提供角色立绘、分支选项、自动播放、存读档、历史记录、画廊和多语言界面。

[安装与试玩](#第一次试玩) · [剧本与资源](Docs/ScriptGuide.md) · [行演出编辑器](Docs/RowPerformanceEditor.md) · [命令手册](Docs/CommandReference.md) · [本地化](Docs/VNLocalizationGuide.md) · [C# 接口](Docs/VNAPIReference.md) · [旧项目升级](Docs/UpgradeGuide.md)

## 第一次试玩

需要 Unity 2022.3 或更高版本、可访问包源的网络环境和一个可打开的 Unity 项目。已有项目请先阅读[升级指南](Docs/UpgradeGuide.md)。

1. 打开 **Window → Package Manager**，点击 **+ → Add package from git URL**，填入 `https://github.com/Fakecorps/VNovelizer.git`。
2. 等待包解析与编译。插件通过 Package Manager 安装 PrimeTween，最低支持版本为 `1.4.11`。首次配置可能写入项目的 `Packages/manifest.json`。如果菜单不完整，打开 **VNovelizer → 依赖安装状态与重试** 查看原因。
3. 打开 **VNovelizer → 一键初始化 (Setup Wizard)**，点击 **初始化或重新检查依赖**。向导会登记 Addressables 资源，检查 TextMesh Pro、本地化和输入设置。如果出现 TMP 导入窗口，请完成导入。如果输入设置改为 Both，请重启 Unity。
4. 打开一个场景。在向导中点击 **创建三行示例并打开**。示例使用 `VN_FirstScene` 作为文件名，已有同名剧本时自动追加编号。未设置的剧本路径会采用项目工作目录。
5. 在行演出编辑器点 **从本行试玩**。看到“石阶上，有张纸条在风里打着转。”后，按空格或回车推进。打字过程中按一次会先显示完整台词。

安装指定分支时，在地址后加 `#分支名`。使用本地副本时，选择 **Add package from disk** 并指定仓库根目录的 [package.json](package.json)。

## 写自己的第一章

打开 **VNovelizer → 剧本管理器**，新建 `Station.xlsx`。保留表头，在下面四个字段中填写内容，其他单元格留空。

| ID | Speaker | Text | Command |
| --- | --- | --- | --- |
| S01 | | 末班车还有一分钟进站。 | |
| S02 | 小满 | 你有没有听见，站台下面有人在敲门？ | `wait(0.3) -> showDialogue(typewriter)&@Confirm:wait(0.2) -> nextline()` |
| S03 | | 第三声响起时，列车停了。 | |

保存 Excel，回到剧本管理器点 **从头试玩**。第 2 行会先停顿，再逐字显示台词。确认后再等 0.2 秒进入下一行。要让玩家选择是否下车，可以继续照着[两条分支汇合的例子](Docs/ScriptGuide.md)修改。

## 选择启动方式

| 目标 | 操作 |
| --- | --- |
| 从当前章开头检查 | 在剧本管理器点 **从头试玩**。编辑模式会先转换工作簿。 |
| 反复调整一句台词 | 双击预览行，改完命令后点 **从本行试玩**。 |
| 设置标题菜单的「新游戏」 | 选中剧本，点 **设为默认开局**。在 **Edit → Project Settings → VNovelizer** 指定可选的起始行并点 **检查开局与剧本地址**。 |
| 随场景直接开始 | 在场景对象上挂载 `VNRuntimeInitializer` 并启用自动开始。未填写剧本名时使用项目默认开局。 |
| 从自己的游戏流程启动 | 在脚本中调用 `VNAPI.StartGame("Station", "S02")`，见 [C# 接入示例](Docs/VNAPIReference.md)。 |

编辑器的试玩请求只用于本次 Play。退出后再按 Unity 的 Play，会回到场景原有的启动方式。已有主菜单预制体或场景组件如果填写了剧本名，优先使用该值。

## 日常工作

| 要做的事 | 从哪里开始 |
| --- | --- |
| 填写立绘、背景、声音，安排分支和变量 | [剧本与资源](Docs/ScriptGuide.md) |
| 用节点或文本编辑命令，查看将写入的内容 | [行演出编辑器](Docs/RowPerformanceEditor.md) |
| 查阅顺序、并行、跳转和确认时机 | [命令手册](Docs/CommandReference.md) |
| 导出译表，翻译剧情与界面 | [本地化指南](Docs/VNLocalizationGuide.md) |
| 给已有项目接入剧情或自定义按钮 | [运行时 API](Docs/VNAPIReference.md) |
| 恢复旧配置、处理同步冲突、找回剧本 | [升级与恢复](Docs/UpgradeGuide.md) |

准备发布时，先检查默认开局和剧本地址，为目标平台构建 Addressables 内容，再构建 Player。建议在实际构建中验证新游戏、跨章跳转、读档和语言切换。

## 项目与许可

[飞书文档](https://my.feishu.cn/wiki/space/7589983850810346443) · [作者主页](https://space.bilibili.com/353379364) · [提交问题](https://github.com/Fakecorps/VNovelizer/issues) · [版本发布](https://github.com/Fakecorps/VNovelizer/releases)

框架采用 [MIT 许可证](LICENSE.md)。请保留版权和许可声明。作者希望使用本框架制作游戏的开发者不要将框架源码直接作为资产包转售。第三方库及示例素材请按各自的许可使用。

| 来源 | 用途 |
| --- | --- |
| [LitJson](Runtime/3rdParty/LitJson/LICENSE.md)、[Coffee.UIParticle](Runtime/3rdParty/UIPraticle/LICENSE.md)、[Alchemy · Annulus Games](https://github.com/annulusgames) | 序列化、粒子和编辑器扩展 |
| [D-wheat Music](https://itch.io/profile/d-wheat-music) | 示例音乐 moonlight chill、piano lofi |
| [One Level Studio](https://itch.io/profile/onelevelstudio)、[Prinbles](https://prinbles.itch.io/)、[K-ramstack](https://k-ramstack.itch.io/) | 界面、图标与边框 |
| [Noraneko Games](https://itch.io/profile/noranekogames) | 示例背景 |

Copyright © 2026 Fakecorps.
