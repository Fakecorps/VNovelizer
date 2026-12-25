# 在 Unity 项目中调用 VNovelizer

[回到首页](../README.md) · [示例剧本](ScriptGuide.md) · [本地化](VNLocalizationGuide.md) · [接口源码](../Runtime/Scripts/VNovelizer/Core/Utils/API.cs)

运行时入口为 `VNovelizer.Core.API.VNAPI`。使用自定义程序集定义时，在调用方的程序集引用中加入 `VNovelizer.Runtime`。以下例子使用已转换并登记的 `Station.csv`。

## 从自己的按钮启动剧情

新建 `StationControls.cs`，将组件挂到场景对象上。把开始按钮的 `On Click` 绑定到 `StartStory`。如果这个场景由按钮决定何时进入剧情，请关闭场景里 `VNRuntimeInitializer` 的自动开始。

```csharp
using UnityEngine;
using VNovelizer.Core.API;

public sealed class StationControls : MonoBehaviour
{
    public void StartStory()
    {
        VNAPI.StartGame("Station", "S02");
    }

    public void AdvanceDialogue()
    {
        if (!VNAPI.HasGameplayPanel() || !VNAPI.CanInteractGameplay())
            return;

        if (VNAPI.IsDialogueTyping())
            VNAPI.CompleteDialogueTyping();
        else
            VNAPI.NextLine();
    }

    public void PrintPosition()
    {
        if (VNAPI.TryGetCurrentLineId(out var id))
            Debug.Log($"{VNAPI.GetCurrentScriptName()} / {id}");
    }
}
```

`StartGame` 接收不带扩展名的剧本名，第二个参数是行 ID。只传 `"Station"` 会从剧本开头开始。加载资源和创建面板需要时间，因此不要在调用后立即假定对话框已存在。

`AdvanceDialogue` 适合绑定到自己的对话推进按钮。框架已有空格和回车输入，同一个按键只绑定一套推进逻辑。`PrintPosition` 可用于核对分支位置，例子里的 `S02` 是工作簿 ID，和第几行数据没有固定对应关系。

## 在运行中读取状态

以下方法均通过 `VNAPI` 调用。

| 需要的数据 | 接口与返回值 |
| --- | --- |
| 当前剧本与记录 | `GetCurrentScriptName()`、`TryGetCurrentLineId(out var id)`。当前索引无效时后者返回 `false` |
| 行索引 | `GetCurrentLineIndex()` 从 0 开始。需要持久定位时优先保存剧本名和行 ID |
| 演出上下文 | `GetCurrentLineContext()`、`GetCurrentLineColumn("Text")`。未进入有效行或列名未知时，列值可能为 `null` |
| 游戏状态 | `GetGameState()` 获取状态，`CanInteractGameplay()` 判断能否操作剧情 |
| 面板 | `HasGameplayPanel()`、`TryGetGameplayPanel(out var panel)`。面板存在和允许交互要分别判断 |
| 推进 | `NextLine()` 正常推进，`NextLineWithoutAnimation()` 用于无动画推进 |

## 变量、速度与翻译

先在 Flag 编辑器定义变量及作用域。`Save` 变量随存档快照还原，`Global` 变量跨存档保留。下面的方法可放在自己的游戏逻辑中。

```csharp
using VNovelizer.Core.API;

public static class StationState
{
    public static void CollectTicket()
    {
        VNAPI.SetIntFlag("Tickets", VNAPI.GetIntFlag("Tickets") + 1);
        VNAPI.SetBoolFlag("Knocked", true);
    }

    public static string TicketLabel()
    {
        return VNAPI.GetUiText("ui.station.ticket", "获得车票");
    }
}
```

| 操作 | 接口 |
| --- | --- |
| 读写布尔、整数、字符串 | `GetBoolFlag` / `SetBoolFlag`、`GetIntFlag` / `SetIntFlag`、`GetStringFlag` / `SetStringFlag` |
| 读写打字速度 | `GetTextSpeed()`、`SetTextSpeed(0.05f)`，单位为秒每字 |
| 读写自动播放间隔 | `GetAutoSpeed()`、`SetAutoSpeed(2f)`，单位为秒 |
| 判断是否启用翻译 | `IsLocalizationEnabled()` |
| 按当前剧本的行 ID 读取 | `TryGetLocalizedText("S02", out var text)`、`TryGetLocalizedSpeaker("S02", out var speaker)` |
| 按完整键读取 | `TryGetLocalizedByFullKey("Station.S02.text", out var value)` |
| 获取带备用值的 UI 文案 | `GetUiText("ui.station.ticket", "获得车票")` |

## 访问界面和演出

组件引用可能随面板关闭、重新加载而变化。再次使用前检查引用，尤其是切换场景或重新开始剧情之后。

| 用途 | 常用方法 |
| --- | --- |
| 背景和立绘 | `GetBG_F()`、`GetBG_B()`、`GetCharImage("M")`、`GetCharRect("M")` |
| 角色朝向 | `GetCharScaleX("M")`、`SetCharScaleX("M", -1f)` |
| 对话和说话人 | `GetDialogueText()`、`GetSpeakerText()`、`GetSpeakerBox()`、`GetDialogueBoxRect()`、`SetSpeaker`、`SetSpeakerBox` |
| 文字外观 | `SetDialogueTextColor`、`SetDialogueTextSize`、`RestoreDefaultDialogueTextProperties()` |
| 简短提示 | `ShowPrompt("获得车票", 2f)` |
| 执行单条命令 | `ExecuteCommand("shake(dialogue,0.2,4)")`。需要控制多个命令的时序时，优先写进剧本 |
| 特效 | `GetEffectLayer()` 获取挂点，`RegisterEffect` 和 `UnregisterEffect` 管理特效名，`GetActiveEffectNames()` 返回列表副本 |
| 视频 | `PlayVideo(videoName, onComplete)`、`StopVideo()` |
| 协程 | 用 `StartCoroutine(routine)` 返回的句柄调用 `StopCoroutine(handle)` |

`ClearAllEffects()` 会清理整个特效层和登记记录。`StopAllCoroutines()` 的影响范围也超出单个按钮或脚本。只想停掉自己的效果时，请保留对应的对象或协程句柄。
