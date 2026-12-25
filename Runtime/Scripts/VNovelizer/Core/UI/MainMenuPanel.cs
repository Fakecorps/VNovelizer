using static VNovelizer.Core.Localization.VNLocalizationService;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 主界面面板
/// </summary>
public class MainMenuPanel : BasePanel
{
    #region 私有变量
    private bool _isStartingGame = false;

    #endregion

    #region Inspector 配置

    [Header("开始游戏设置")]
    [SerializeField, Tooltip("主界面点击新游戏时加载的默认剧本名称（不含扩展名）")]
    private string defaultScriptName = "";

    [SerializeField, Tooltip("留空则从剧本开头开始，填写则从指定行 ID 开始")]
    private string defaultLineID = "";

    #endregion
    
    #region UI控件引用

    [SerializeField] private Button newGameBtn;
    [SerializeField] private Button loadGameBtn;
    [SerializeField] private Button galleryBtn;
    [SerializeField] private Button settingsBtn;
    [SerializeField] private Button quitBtn;
    
    #endregion
    
    #region 初始化
    
    protected override void Awake()
    {
        base.Awake();
        
        UIManager.GetInstance().Init();
        
        // 初始化控件
        InitializeControls();
        
        // 绑定事件
        BindEvents();
    }
    
    /// <summary>
    /// 初始化控件
    /// </summary>
    private void InitializeControls()
    {
        newGameBtn = GetControl<Button>("NewGameBtn");
        loadGameBtn = GetControl<Button>("LoadGameBtn");
        galleryBtn = GetControl<Button>("GalleryBtn");
        settingsBtn = GetControl<Button>("SettingsBtn");
        quitBtn = GetControl<Button>("QuitBtn");
        
        // 检查关键控件是否存在
        if (newGameBtn == null)
            Debug.LogError("[MainMenuPanel] 找不到 NewGameBtn 按钮！");
        if (loadGameBtn == null)
            Debug.LogError("[MainMenuPanel] 找不到 LoadGameBtn 按钮！");
        if (galleryBtn == null)
            Debug.LogWarning("[MainMenuPanel] 找不到 GalleryBtn 按钮（可选）");
        if (settingsBtn == null)
            Debug.LogError("[MainMenuPanel] 找不到 SettingsBtn 按钮！");
        if (quitBtn == null)
            Debug.LogError("[MainMenuPanel] 找不到 QuitBtn 按钮！");
    }
    
    /// <summary>
    /// 绑定事件
    /// </summary>
    private void BindEvents()
    {
        if (newGameBtn != null)
            newGameBtn.onClick.AddListener(OnNewGameBtnClick);
        if (loadGameBtn != null)
            loadGameBtn.onClick.AddListener(OnLoadGameBtnClick);
        if (galleryBtn != null)
            galleryBtn.onClick.AddListener(OnGalleryBtnClick);
        if (settingsBtn != null)
            settingsBtn.onClick.AddListener(OnSettingsBtnClick);
        if (quitBtn != null)
            quitBtn.onClick.AddListener(OnQuitBtnClick);
    }
    
    /// <summary>
    /// 解绑事件（用于清理）
    /// </summary>
    private void UnbindEvents()
    {
        if (newGameBtn != null)
            newGameBtn.onClick.RemoveListener(OnNewGameBtnClick);
        if (loadGameBtn != null)
            loadGameBtn.onClick.RemoveListener(OnLoadGameBtnClick);
        if (galleryBtn != null)
            galleryBtn.onClick.RemoveListener(OnGalleryBtnClick);
        if (settingsBtn != null)
            settingsBtn.onClick.RemoveListener(OnSettingsBtnClick);
        if (quitBtn != null)
            quitBtn.onClick.RemoveListener(OnQuitBtnClick);
    }
    
    #endregion
    
    #region Unity生命周期
    
    protected override void OnEnable()
    {
        base.OnEnable();
        
        // 确保UIManager已初始化（主菜单场景可能没有初始化UIManager）
        if (UIManager.GetInstance() != null && !UIManager.GetInstance().IsInitialized)
        {
            UIManager.GetInstance().Init();
        }
        
        // 每次打开面板时刷新存档状态
        RefreshSaveButtonState();
    }
    
    public override void ShowMe()
    {
        gameObject.SetActive(true);

        // 重新显示时复位"开始游戏中"闭锁：MainMenuPanel 是常驻实例（退出演出后
        // 再次 Show 的是同一个对象），若不复位，上次点击"新游戏"时禁用的按钮
        // 会永久保持不可交互，玩家回到主菜单后彻底点不动任何按钮。
        _isStartingGame = false;
        SetMenuInteractable(true);

        // 刷新存档按钮状态
        RefreshSaveButtonState();
    }
    
    public override void HideMe()
    {
        gameObject.SetActive(false);
    }
    
    private void OnDestroy()
    {
        // 清理事件监听
        UnbindEvents();
    }
    
    #endregion
    
    #region 按钮事件处理

    /// <summary>
    /// 开始新游戏按钮点击
    /// </summary>
    private void OnNewGameBtnClick()
    {
        if (_isStartingGame)
            return;

        if (VNManager.GetInstance() == null)
        {
            Debug.LogError("[MainMenuPanel] VNManager 未初始化！");
            return;
        }

        // 使用 Inspector 中配置的默认剧本名称和行 ID（未配置时回退内置默认值）
        bool useProject = string.IsNullOrWhiteSpace(defaultScriptName);
        string scriptName = useProject ? VNProjectConfig.Instance.DefaultScriptName : defaultScriptName;
        string lineID = useProject ? VNProjectConfig.Instance.DefaultLineId : defaultLineID;
        if (string.IsNullOrWhiteSpace(scriptName))
        {
            UIManager.GetInstance().Show<ConfirmPanel>(panel =>
                panel.Show("无法开始游戏", "未设置开局剧本。请在项目设置的 VNovelizer 页面选择默认剧本。", null));
            return;
        }
        scriptName = scriptName.Trim();
        lineID = lineID?.Trim() ?? "";

        StartCoroutine(StartNewGameFlow(scriptName, lineID));
    }
    /// <summary>
    /// 协程方法，按照顺序执行事件流，私有方法
    /// </summary>
    /// <param name="scriptName"></param>
    /// <param name="lineID"></param>
    /// <returns></returns>
    private IEnumerator StartNewGameFlow(string scriptName, string lineID)
    {
        _isStartingGame = true;

        // 先禁用主菜单交互，防止重复点击
        SetMenuInteractable(false);

        Debug.Log($"[MainMenuPanel] 开始新游戏流程: 剧本={scriptName}, 行ID={lineID}");

        // 1. 先显示常驻加载界面
        UIManager.GetInstance().Show<LoadingProgressPanel>();

        // 2. 强制刷新 UI，并至少等一帧，让 loading 真正显示到屏幕上
        Canvas.ForceUpdateCanvases();
        yield return null;

        // 3. 此时再隐藏主菜单自己，但不要用 HidePanel 销毁
        HideMe();

        // 4. 再开始游戏逻辑
        VNManager.GetInstance().StartGame(scriptName, lineID);
    }
    /// <summary>
    /// 关闭目录的点击功能，私有方法
    /// </summary>
    /// <param name="interactable"></param>
    
    private void SetMenuInteractable(bool interactable)
    {
        if (newGameBtn != null) newGameBtn.interactable = interactable;
        if (loadGameBtn != null) loadGameBtn.interactable = interactable;
        if (galleryBtn != null) galleryBtn.interactable = interactable;
        if (settingsBtn != null) settingsBtn.interactable = interactable;
        if (quitBtn != null) quitBtn.interactable = interactable;
    }
    
    /// <summary>
    /// 加载游戏按钮点击
    /// </summary>
    private void OnLoadGameBtnClick()
    {
        // 【Fix-28】判空：与 SetMenuInteractable 风格对齐，模板覆写缺按钮时不 NRE
        if (loadGameBtn != null && !loadGameBtn.interactable)
        {
            Debug.LogWarning("[MainMenuPanel] 没有可用的存档");
            return;
        }
        
        // 显示存档加载面板
        UIManager.GetInstance().Show<SaveLoadPanel>(
            (panel) =>
            {
                if (panel != null)
                {
                    panel.SetMode(SaveLoadPanel.Mode.Load);
                }
            }
        );
    }
    
    /// <summary>
    /// 画廊按钮点击
    /// </summary>
    private void OnGalleryBtnClick()
    {
        // 显示画廊面板
        UIManager.GetInstance().Show<GalleryPanel>();
    }
    
    /// <summary>
    /// 设置按钮点击
    /// </summary>
    private void OnSettingsBtnClick()
    {
        // 显示设置面板
        UIManager.GetInstance().Show<SettingsPanel>();
    }
    
    /// <summary>
    /// 退出按钮点击
    /// </summary>
    private void OnQuitBtnClick()
    {
        // 显示确认对话框
        UIManager.GetInstance().Show<ConfirmPanel>(
            (panel) =>
            {
                if (panel != null)
                {
                    panel.Show(
                        GetUi("ui.quit.title", "退出游戏"),
                        GetUi("ui.quit.question", "确定要退出游戏吗？"),
                        () =>
                        {
                            // 确定退出
                            Debug.Log("[MainMenuPanel] 退出游戏");
                            Application.Quit();
                            
                            // 在编辑器中，Application.Quit() 不会生效，使用这个替代
                            #if UNITY_EDITOR
                            UnityEditor.EditorApplication.isPlaying = false;
                            #endif
                        },
                        null // 取消无需操作
                    );
                }
            }
        );
    }
    
    #endregion
    
    #region 辅助方法
    
    /// <summary>
    /// 刷新存档按钮状态
    /// </summary>
    private void RefreshSaveButtonState()
    {
        if (loadGameBtn == null) return;
        
        // 检查是否存在存档
        bool hasSave = SaveManager.GetInstance()?.HasReadableSave() == true;
        loadGameBtn.interactable = hasSave;
        
        if (hasSave)
        {
            Debug.Log("[MainMenuPanel] 检测到存档，加载按钮已启用");
        }
        else
        {
            Debug.Log("[MainMenuPanel] 未检测到存档，加载按钮已禁用");
        }
    }
    
    #endregion
}