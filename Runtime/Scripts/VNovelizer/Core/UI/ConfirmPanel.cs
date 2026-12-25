using static VNovelizer.Core.Localization.VNLocalizationService;
using System;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using UnityEngine.Events;

public class ConfirmPanel : BasePanel
{
    [SerializeField]private TextMeshProUGUI messageText;
    [SerializeField]private Button yesBtn;
    [SerializeField]private Button noBtn;

    private UnityAction onConfirmCallback;
    private UnityAction onCancelCallback;
    private Image preview;
    private Vector4 originalMargin;
    protected override void Awake()
    {
        base.Awake();
        messageText = GetControl<TextMeshProUGUI>("Message");
        yesBtn = GetControl<Button>("Yes");
        noBtn = GetControl<Button>("No");

        // 【Fix-28】判空保护：模板覆写缺控件时不再 Awake 阶段 NRE
        if (yesBtn != null) yesBtn.onClick.AddListener(OnYesClick);
        else Debug.LogError("[ConfirmPanel] 找不到 Yes 按钮！");
        if (noBtn != null) noBtn.onClick.AddListener(OnNoClick);
        else Debug.LogError("[ConfirmPanel] 找不到 No 按钮！");
    }

    /// <summary>
    /// 显示弹窗
    /// </summary>
    /// <param name="title">标题</param>
    /// <param name="message">内容</param>
    /// <param name="onConfirm">点击确定的回调</param>
    /// <param name="onCancel">点击取消的回调(可选)</param>
    public void Show(string title, string message, UnityAction onConfirm, UnityAction onCancel = null)
    {

        if (preview != null) preview.gameObject.SetActive(false);
        if (messageText != null)
        {
            if (preview != null) messageText.margin = originalMargin;
            messageText.richText = false;
            messageText.enableAutoSizing = true;
            messageText.fontSizeMin = 20;
            messageText.text = string.IsNullOrWhiteSpace(title) ? message : title + "\n" + message;
        }
        bool choice = onConfirm != null || onCancel != null;
        if (noBtn != null) noBtn.gameObject.SetActive(choice);
        SetLabel(yesBtn, choice ? GetUi("ui.confirm.yes", "是") : GetUi("ui.confirm.ok", "确定"));
        SetLabel(noBtn, GetUi("ui.confirm.no", "否"));
        onConfirmCallback = onConfirm;
        onCancelCallback = onCancel;

        ShowMe();
    }

    private static void SetLabel(Button button, string text)
    {
        var label = button != null ? button.GetComponentInChildren<TMP_Text>(true) : null;
        if (label != null) label.text = text;
    }

    internal void ShowPreview(Sprite sprite)
    {
        if (messageText == null || sprite == null || messageText.rectTransform.rect.width < 600f) return;
        if (preview == null)
        {
            originalMargin = messageText.margin;
            preview = new GameObject("SavePreview", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            preview.rectTransform.SetParent(messageText.transform, false);
            preview.rectTransform.anchorMin = preview.rectTransform.anchorMax = new Vector2(0, .5f);
            preview.rectTransform.pivot = new Vector2(0, .5f);
            preview.rectTransform.sizeDelta = new Vector2(220, 124);
            preview.preserveAspect = true;
            preview.raycastTarget = false;
        }
        messageText.margin = originalMargin + new Vector4(240, 0, 0, 0);
        preview.sprite = sprite;
        preview.gameObject.SetActive(true);
    }

    private void OnYesClick() => Finish(onConfirmCallback);
    private void OnNoClick() => Finish(onCancelCallback);

    private void Finish(UnityAction action)
    {
        onConfirmCallback = onCancelCallback = null;
        ClosePanel();
        action?.Invoke();
    }

    private void ClosePanel()
    {
        UIManager.GetInstance().HidePanel("ConfirmPanel");
    }
}