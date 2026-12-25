# 剧本命令手册

[回到首页](../README.md) · [剧本与资源](ScriptGuide.md) · [行演出编辑器](RowPerformanceEditor.md)

命令写在工作簿的 `Command` 列，或在行演出编辑器的文本区输入。命令名称、括号、分隔符使用半角字符。台词写入 `Text`，说话人写入 `Speaker`。

## 控制时间和顺序

| 写法 | 执行效果 |
| --- | --- |
| `wait(0.3) -> showDialogue(direct)` | 等 0.3 秒，然后一次显示本行台词 |
| `[wait(0.4) & shake(dialogue,0.2,4)] -> showDialogue(typewriter)` | 等待和震动同时开始，两者都结束后开始打字 |
| `showDialogue(direct)&@Confirm:wait(0.2) -> nextline()` | 先显示台词，玩家确认后等 0.2 秒，再进入下一行 |
| `showDialogue(direct)&@Confirm:jump(S04)` | 确认后跳到本章的 S04 |

- `->` 从左向右依次执行，`[]` 将一组动作放在一起。命令链中 `&` 优先于 `->`。要明确表示并行，使用方括号包住并行动作。
- 仅用 `&` 串起多条命令的旧写法会走兼容逻辑。迁移旧脚本时，把必须排队执行的动作改用 `->`，再单独检查需要同时播放的动作。
- `@Confirm:` 划分进入段和出口段，每行只写一次。无出口段时按正常方式推进。写了出口动作并希望继续下一行时，在末尾显式写 `nextline()`。
- 跳转、切换剧本和选项放在命令链末尾。希望立即显示选项时把 `choice` 放在进入段末尾，此时每个选项自行决定后续动作，单独的出口段不会执行。希望读完台词、确认后才弹出选项时，把 `choice` 放在出口段末尾。

## 对话与舞台

普通行按工作簿数据列显示内容。使用 `showDialogue`、`showChar` 等系统命令定制演出时，应将需要的动作写进命令链。比如，中间的角色先出现，停顿后才说话，可以这样写。

```text
showbg() -> showChar(M) -> wait(0.3) -> showDialogue(typewriter)
@Confirm:
nextline()
```

在这行填写 `Background`、`CharMid` 和 `Text`。如果还需要配音，可加 `playVoice()` 读取本行的语音配置。

| 命令 | 用途 |
| --- | --- |
| `showbg()`、`showChar(M)` | 使用本行背景和中间槽立绘。槽位可换成 L、ML、M、MR 或 R |
| `showDialogue(typewriter)`、`showDialogue(direct)` | 逐字或整句显示台词 |
| `showprompt(获得车票,2)` | 显示持续 2 秒的提示 |
| `t_color(255,220,160)`、`t_size(32)` | 调整正文颜色和字号 |
| `settextspeed(0.05)`、`setautospeed(2)` | 设置每字时间和自动播放等待时间，单位为秒 |
| `shake(dialogue,0.2,4)` | 震动对话框，目标也可用 `screen` 或槽位代码 |
| `charmove(M,100,0,0.4)` | 移动中间槽的立绘，耗时 0.4 秒 |
| `charfadein(L,0.5)`、`charfadeout(L,0.5)` | 左侧立绘淡入或淡出 |
| `charflip(M)` | 水平翻转中间槽的立绘 |
| `bgtrans(StationNight,fade,1)` | 使用已登记的背景图进行过渡 |
| `playBGM()`、`playVoice()`、`playsfx(Bell)` | 使用本行音乐、配音或已登记的音效 |
| `hide()` | 暂时隐藏对话界面 |
| `exit()` | 结束当前演出并返回主菜单 |

参数面板可查看当前命令的可选参数和资源候选。立绘移动、翻转和淡入淡出依赖对应的角色，先检查这一行的立绘列。

## 分支与条件

下面的两个选项分别跳到 `A01`、`B01`。两个目标行都要存在。多行写法适合在行演出编辑器中编辑。

```text
showDialogue(typewriter) -> choice{
    下车看看,jump(A01),
    留在车上,jump(B01)
}
```

| 命令 | 用途 |
| --- | --- |
| `jump(S04)` | 按行 ID 在本剧本内跳转 |
| `jumpif(Knocked,Secret)` | 布尔变量为真时跳转 |
| `jumpifnot(Knocked,S04)` | 布尔变量为假时跳转 |
| `jumpif(Tickets >= 2,Gate)` | 比较整数变量与给定值 |
| `loadscript(Chapter2,C01)` | 进入另一份剧本的指定行。省略行号则从头开始 |
| `loadscriptif(Knocked,Chapter2,C01)` | 条件满足时切换剧本 |
| `loadscene(StationHall)` | 切换 Unity 场景，先将目标场景加入构建配置 |

先在 **Flag 编辑器** 中声明变量，并选好类型和作用域。下面几条命令可分别用于玩家行动、道具获取和命名。

| 用途 | 写法 |
| --- | --- |
| 记住玩家敲过门 | `setboolflag(Knocked,true)` |
| 把剩余票数设为 2 | `setintflag(Tickets,2)` |
| 再获得一张票 | `setintflag(Tickets,+1)` |
| 保存玩家名字 | `setstringflag(PlayerName,小满)` |

变量名区分大小写。相对加减使用 `+1`、`-1` 等写法。需要直接赋值为负数时可写 `setintflag(Score,=-1)`。条件不成立的情况也要试玩，确认剧情能沿预期路线继续。

## 排查停在当前行的情况

1. 如果正在打字，先确认一次完成打字，再确认一次推进。
2. 如果显示了选项，选择其中一项并核对目标行 ID。
3. 如果出口段只有等待或音效，检查是否漏写了 `nextline()` 或跳转。
4. 如果行号已变化但台词没有更新，检查该行是否使用了定制演出，并确认命令链中包含 `showDialogue`。
