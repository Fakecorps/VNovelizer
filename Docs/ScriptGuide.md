# 从工作簿到第一条分支

[回到首页](../README.md) · [编辑行演出](RowPerformanceEditor.md) · [查命令](CommandReference.md) · [同步与恢复](UpgradeGuide.md)

以下示例使用 `Station.xlsx`。全程只需要文字，立绘和背景可以稍后再加。

## 建立工作簿

1. 在 **Edit → Project Settings → VNovelizer** 检查 Excel 源文件夹和 CSV 输出文件夹。两个目录都要位于项目的 `Assets` 内。
2. 在 **VNovelizer → 剧本管理器** 点 **新建**，将 `Station.xlsx` 保存到源文件夹或其子目录。如果已按首页创建此文件，直接双击文件名打开。
3. 在第一个工作表填写剧情。每条记录使用唯一的 `ID`。推荐用 `S01` 一类文本编号，避免 Excel 把 `001` 变成 `1`。
4. 保存并关闭工作簿，点 **全部转换**。默认开启的自动转换也会扫描变动。出现失败清单时，先查看对应的文件名和错误原因。

工作簿可以按子目录整理，输出 CSV 按文件名区分。因此 `第一幕/Station.xlsx` 和 `第二幕/Station.xlsx` 会冲突。请先给章节取不同的文件名。

## 让两条路线回到同一站台

将下列数据填入四个同名列。保留其余表头和空列。表中每个命令都放在本行的一个 `Command` 单元格中。

| ID | Speaker | Text | Command |
| --- | --- | --- | --- |
| S01 | | 末班车还有一分钟进站。 | |
| S02 | 小满 | 你有没有听见，站台下面有人在敲门？ | `wait(0.3) -> showDialogue(typewriter)&@Confirm:wait(0.2) -> nextline()` |
| S03 | 我 | 门开了。我们怎么办？ | `showDialogue(typewriter) -> choice{下车看看,jump(A01),留在车上,jump(B01)}` |
| A01 | | 我踩上站台，鞋底传来三下轻响。 | `showDialogue(direct)&@Confirm:jump(S04)` |
| B01 | | 车窗上映出一只手，指节抵着玻璃。 | `showDialogue(direct)&@Confirm:jump(S04)` |
| S04 | 小满 | 这回，你也听见了吧。 | |

点 **从头试玩**，在 `S03` 选择“下车看看”。读完 `A01` 确认后应直接进入 `S04`。再次从 `S03` 试玩，选择“留在车上”，这次应经过 `B01`。如果第一条路线读到了第二条路线，检查 `A01` 的出口跳转和目标行 ID。

## 表头与空格子的含义

新工作簿按以下顺序保留 14 列。旧版 12 列模板缺少 `CharMid_Left` 和 `CharMid_Right`，仍能读取。不要调换列的位置，也不要删掉空的 `Note` 列。

```csv
ID,Speaker,HeadProfile,CharLeft,CharMid_Left,CharMid,CharMid_Right,CharRight,Text,Background,BGM,Voice,Command,Note
```

| 列 | 如何填写 | 留空时 |
| --- | --- | --- |
| ID | 剧本内唯一，供跳转、存档和翻译定位 | 有其他内容的行必须填写 |
| Speaker | 说话人名称或对应的角色 ID | 旁白，不沿用上一位说话人 |
| HeadProfile | 头像，例 `Man#Default#Smile` | 默认演出隐藏头像 |
| CharLeft、CharMid_Left、CharMid、CharMid_Right、CharRight | 从左到右对应 `L`、`ML`、`M`、`MR`、`R` | 默认演出隐藏该槽位 |
| Text | 正文，可使用 TMP 富文本 | 本行无正文 |
| Background | 已登记的背景名称 | 沿用之前的背景 |
| BGM | 已登记的音乐名称，或 `stop`、`pause`、`resume` | 不切换当前音乐 |
| Voice | 配音文件名。填 `false` 可关闭自动配音，之后填写具体文件名可重新开启 | 自动配音开启时按行 ID 查找，如 `S02.mp3` |
| Command | 本行的命令或命令链 | 按数据列执行默认演出 |
| Note | 策划备注 | 对播放无影响 |

## 添加立绘和资源

在 **角色编辑器** 新建角色，使用 `Man` 作为角色 ID。为立绘添加 `Default` 分组，再添加名为 `Smile` 的表情并指定 Sprite。把 `Man#Default#Smile` 写入 `CharMid`，即可让该角色出现在中间。头像有独立的分组和图片，需要在角色中单独配置。

连续五行都希望角色留在中间，就在这五行都填写 `CharMid`。使用 `charmove(M,100,0,0.4)` 等立绘命令时，也要在同一行填好对应槽位。只想在编辑器里给角色起个方便搜索的名称，可改 **编辑器显示名**，保留剧本引用的 ID。

在 **资源管理器** 选中相应分类，从 Project 窗口拖入已有资产或导入外部文件。给剧本填名称前，确认资源已登记在正确的分类、名称没有冲突。自定义 UI 可在项目设置点 **从模板创建自定义 UI…**，制作自己的预制体并配置覆写。

## 变量与画廊

在 **Flag 编辑器** 创建 `Knocked`，类型选 `Bool`，默认值设为 `false`。想让它随读档回退时选 `Save`，跨存档保留时选 `Global`。可以把 `A01` 的命令改成下面这一行。

```text
showDialogue(direct)&@Confirm:setboolflag(Knocked,true) -> jump(S04)
```

之后可在其他行用 `jumpif(Knocked,Secret)` 进入隐藏剧情。先在当前工作簿添加目标行 `Secret`。修改变量 ID 前，检查引用清单并核对其他剧本和旧存档。

**画廊编辑器** 可管理 CG、音乐和剧情回放。筛选后确认命中数量、选中项和详情一致。要调整顺序，先清空筛选。修改剧本名或回放起止行 ID 后，重新检查回放范围。
