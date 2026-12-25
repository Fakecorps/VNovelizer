using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using VNovelizer.Core.Commands;
using VNovelizer.Core.Commands.Chain;

public class ChoicePanel : BasePanel
{
    private Transform container;
    private GameObject choiceItemPrefab;
    private List<GameObject> activeItems = new List<GameObject>();

    protected override void Awake()
    {
        base.Awake();
        container = transform.Find("ChoiceContainer");
        // 加载选项预制体（模板覆写优先，fallback 经资源服务链；键即默认地址）
        choiceItemPrefab = VNUIPrefabs.Load(VNUIPrefabKeys.ChoiceItem, VNUIPrefabKeys.ChoiceItem);
    }

    /// <summary>
    /// 显示选项
    /// </summary>
    /// <param name="choices">选项数据列表 (Text, CommandString)</param>
    public void ShowChoices(List<ChoiceData> choices)
    {
        // 【Fix-30】预制体/容器判空：VNUIPrefabs.Load 失败（资源链缺失）时
        // Instantiate(null) 抛 ArgumentNullException 中断 choice 行；container 为 null 时
        // 实例化为场景根对象，面板销毁后孤儿残留。
        if (choiceItemPrefab == null || container == null)
        {
            Debug.LogError("[ChoicePanel] 选项预制体或容器缺失，无法生成选项");
            return;
        }

        // 清理旧按钮
        foreach (var item in activeItems) Destroy(item);
        activeItems.Clear();

        // 生成新按钮
        foreach (var data in choices)
        {
            GameObject btnObj = Instantiate(choiceItemPrefab, container);
            activeItems.Add(btnObj);

            // 设置文字
            TMP_Text textComp = btnObj.GetComponentInChildren<TMP_Text>();
            if (textComp != null) textComp.text = data.Text;

            // 绑定事件
            Button btn = btnObj.GetComponent<Button>();
            btn.onClick.RemoveAllListeners();
            btn.onClick.AddListener(() => OnChoiceClicked(data.Command, data.Chain, -1, -1));
        }

        ShowMe();
    }

    private void OnChoiceClicked(string command, ChainNode chain, int choiceOrdinal, int optionIndex)
    {
        // 关闭面板
        VNManager.GetInstance().TriggerAutoSaveOnChoice();
        VNManager.GetInstance().RecordChoice(choiceOrdinal, optionIndex);
        UIManager.GetInstance().HidePanel("ChoicePanel");

        GameStateManager.GetInstance().SetState(GameState.Gameplay);

        // [Confirm 出口] 选项即本行出口：choice 行声明的 @Confirm: 段不再执行
        VNManager.GetInstance().ConsumeConfirmExit();

        // R11：块语法选项携带 AST 子树 → 经 ChainExecutor 独立执行（支持完整链语法）。
        // 段信息随选项传递：出口段 choice 的选项链按出口段语义推进与埋点。
        // 【Fix-ChoiceChainKey】choiceOrdinal/optionIndex 随点击回传，链内命令自动 key 按链定位。
        if (chain != null)
        {
            VNManager.GetInstance().ExecuteChoiceChain(chain,
                VNovelizer.Core.Commands.ChoiceCommand.LastPushedIsConfirm, choiceOrdinal, optionIndex);
        }
        else if (!string.IsNullOrEmpty(command))
        {
            // 旧语法路径（完全兼容）
            VNManager.GetInstance().ExecuteChoiceCommand(command);
        }
        else
        {
            // 如果选项没配命令（比如只是“继续”），那就直接下一行
            VNManager.GetInstance().NextLine();
        }
    }

    /// <summary>
    /// 追加一个选项按钮。
    /// </summary>
    /// <param name="text">按钮文字（本地化已解析）</param>
    /// <param name="command">旧语法命令文本（可为 null）</param>
    /// <param name="chain">R11 块语法选项链 AST（可为 null = 空链，点击后直接下一行）</param>
    /// <param name="choiceOrdinal">【Fix-ChoiceChainKey】行内顶层 choice 序号（-1 = 嵌套/无自动 key）</param>
    /// <param name="optionIndex">选项序号（链内命令自动 key 用；-1 = 非顶层链）</param>
    public void AddChoice(string text, string command, ChainNode chain = null,
        int choiceOrdinal = -1, int optionIndex = -1)
    {
        // 确保 Container 存在
        if (container == null) container = transform.Find("ChoiceContainer");

        GameObject btnObj = Instantiate(choiceItemPrefab, container);
        activeItems.Add(btnObj);

        TMP_Text textComp = btnObj.GetComponentInChildren<TMP_Text>();
        if (textComp != null) textComp.text = text;

        Button btn = btnObj.GetComponent<Button>();
        btn.onClick.RemoveAllListeners();
        btn.onClick.AddListener(() => OnChoiceClicked(command, chain, choiceOrdinal, optionIndex));

        ShowMe();
    }
}

// 简单的数据结构
public class ChoiceData
{
    public string Text;
    public string Command;

    /// <summary>R11：块语法选项链 AST（旧语法为 null）</summary>
    public ChainNode Chain;
}