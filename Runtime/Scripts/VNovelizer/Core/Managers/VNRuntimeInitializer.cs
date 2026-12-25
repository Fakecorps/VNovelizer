using UnityEngine;

/// <summary>
/// 场景入口可覆盖项目默认剧本和起始行。编辑器从剧本管理器或行演出编辑器
/// 发起的试玩请求仅在本次进入 Play 时生效，退出后恢复场景入口。
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("VNovelizer/VN Runtime Initializer")]
public class VNRuntimeInitializer : MonoBehaviour
{
    [Header("游戏入口（场景无关，任意场景可直接开始）")]
    [Tooltip("启动时加载的剧本名（CSV 文件名，不含扩展名）。留空则使用项目默认剧本")]
    [SerializeField] private string scriptName = "";

    [Tooltip("起始行 ID（可选，留空从剧本开头开始）")]
    [SerializeField] private string startLineID = "";

    [Tooltip("Play 后自动开始游戏（关闭则只在 Inspector 手动点击按钮启动）")]
    [SerializeField] private bool autoStartOnPlay = true;

#if UNITY_EDITOR
    private const string PendingScript = "VNovelizer.Preview.Script";
    private const string PendingLine = "VNovelizer.Preview.Line";
    private static int _previewScene = -1;

    public static void ClearPreview()
    {
        UnityEditor.SessionState.EraseString(PendingScript);
        UnityEditor.SessionState.EraseString(PendingLine);
    }

    public static void Preview(string script, string line)
    {
        ClearPreview();
        if (UnityEditor.EditorApplication.isPlaying)
        {
            VNManager.GetInstance().StartGame(script, line);
            return;
        }
        UnityEditor.SessionState.SetString(PendingScript, script);
        UnityEditor.SessionState.SetString(PendingLine, line ?? "");
        UnityEditor.EditorApplication.isPlaying = true;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoPlayOnPlayMode()
    {
        _previewScene = -1;
        string script = UnityEditor.SessionState.GetString(PendingScript, "");
        string line = UnityEditor.SessionState.GetString(PendingLine, "");
        ClearPreview();
        if (string.IsNullOrEmpty(script)) return;
        _previewScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle;
        VNManager.GetInstance().StartGame(script, line);
    }
#endif

    private void Start()
    {
#if UNITY_EDITOR
        if (_previewScene == gameObject.scene.handle) return;
#endif
        if (autoStartOnPlay) StartGame();
    }

    public void StartGame()
    {
        bool useDefault = string.IsNullOrWhiteSpace(scriptName);
        string script = useDefault ? VNProjectConfig.Instance.DefaultScriptName : scriptName;
        string line = useDefault ? VNProjectConfig.Instance.DefaultLineId : startLineID;
        if (string.IsNullOrWhiteSpace(script))
        {
            Debug.LogWarning("[VNRuntimeInitializer] 请在项目设置中指定默认剧本，或在组件中设置剧本名。");
            return;
        }
        VNManager.GetInstance().StartGame(script.Trim(), line?.Trim() ?? "");
    }

    /// <summary>启动指定剧本（外部代码调用入口）</summary>
    public void StartGame(string script, string lineID = "")
    {
        scriptName = script;
        startLineID = lineID;
        StartGame();
    }
}
