using UnityEditor;
using UnityEngine;
using System.IO;
using VNovelizer.Editor.Bootstrap;

/// <summary>Show installation and playable-content readiness independently.</summary>
public class VNovelizerSetup : EditorWindow
{
    // priority=1 置于 VNovelizer 菜单最顶部（其余编辑器工具从 16 起）
    [MenuItem("VNovelizer/一键初始化 (Setup Wizard)", false, 1)]
    public static void ShowWindow()
    {
        if (!VNDependencyBootstrap.IsReady)
        {
            VNDependencyBootstrap.ShowStatusWindow();
            return;
        }
        GetWindow<VNovelizerSetup>("项目初始化");
    }

    private Vector2 _scroll;
    private string _lastResult;
    private bool _ready;
    private static bool HasTmp => Resources.Load<Object>("TMP Settings") != null ||
        AssetDatabase.LoadAssetAtPath<Object>("Assets/TextMesh Pro/Resources/TMP Settings.asset") != null;
    private static bool _hasInput;
    private static System.DateTime _inputStamp;
    private static bool HasInput
    {
        get
        {
            const string path = "ProjectSettings/ProjectSettings.asset";
            if (!File.Exists(path)) return false;
            var stamp = File.GetLastWriteTimeUtc(path);
            if (_inputStamp != stamp)
            {
                _hasInput = File.ReadAllText(path).Contains("activeInputHandler: 2");
                _inputStamp = stamp;
            }
            return _hasInput;
        }
    }
    private static bool HasLocale => EditorBuildSettings.TryGetConfigObject(
        "com.unity.localization.settings",out UnityEngine.Localization.Settings.LocalizationSettings settings) && settings != null;

    private static void Step(bool done,string title,string next)
    {
        EditorGUILayout.LabelField((done ? "✓  " : "○  ") + title,EditorStyles.boldLabel);
        if (!done) EditorGUILayout.LabelField(next,EditorStyles.wordWrappedLabel);
        GUILayout.Space(4);
    }

    private void OnGUI()
    {
        _scroll = EditorGUILayout.BeginScrollView(_scroll);
        GUILayout.Label("从安装到首次试玩",EditorStyles.boldLabel);
        EditorGUILayout.HelpBox("初始化会注册 Addressables 资源，检查 TMP 和本地化设置，补全源语言 Locale，必要时将 Active Input Handling 设为 Both。可能写入 Assets 与 ProjectSettings。已有美术资源保留在原目录。",MessageType.Info);
        Step(VNDependencyBootstrap.IsReady,"包依赖","请打开「依赖安装状态与重试」。");
        Step(VNAddressablesRegistrar.IsManagedMode,"资源组","初始化后检查 VNovelizer 资源组。");
        Step(HasTmp,"TMP Essential Resources","在导入窗口确认导入。");
        Step(HasLocale,"本地化设置","请检查 Localization Settings。");
        Step(HasInput,"输入系统","修改后需要重启编辑器。");
        using(new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
        {
            if (GUILayout.Button("初始化或重新检查依赖",GUILayout.Height(29)))
            {
                try { SetupAll(); }
                catch (System.Exception e) { _lastResult = e.Message; _ready = false; }
            }
            if (!string.IsNullOrEmpty(_lastResult)) EditorGUILayout.HelpBox(_lastResult,_ready ? MessageType.Info : MessageType.Warning);
            EditorGUILayout.Space();
            bool configured = VNProjectConfig.TryGetInstance(out var cfg) &&
                Directory.Exists(cfg.GetExcelFolderPath()) && Directory.Exists(cfg.GetCsvOutputPath());
            Step(configured,"剧本路径","选择 Excel 源目录和 CSV 输出目录，或创建示例。若旧配置无法读取，请先到项目设置修复。");
            Step(configured && !string.IsNullOrWhiteSpace(cfg.DefaultScriptName),"默认开局（可选）","在剧本管理器选中一个剧本，点击「设为默认开局」。");
            if (GUILayout.Button("打开项目设置")) SettingsService.OpenProjectSettings("Project/VNovelizer");
            if (GUILayout.Button("创建三行示例并打开"))
            {
                try { CreateSample(); }
                catch (System.Exception e) { _lastResult = e.Message; _ready = false; }
            }
            if (GUILayout.Button("打开剧本管理器")) ScriptManagerWindow.ShowWindow();
            EditorGUILayout.HelpBox("在任意场景使用「从本行试玩」。正式入口可挂 VNRuntimeInitializer 或调用 StartGame。发布前构建 Addressables。",MessageType.None);
        }
        EditorGUILayout.EndScrollView();
    }

    internal static void CreateSample()
    {
        var config=VNProjectSettingsProvider.LoadOrCreateConfig();
        if (config == null) throw new IOException("配置无法加载，请先在项目设置中修复。");
        if (config.ExcelSourceFolder == null || config.CsvOutputFolder == null)
        {
            Directory.CreateDirectory(VNProjectPaths.ExcelFolder);
            Directory.CreateDirectory(VNProjectPaths.ScriptsFolder);
            AssetDatabase.Refresh();
            if (config.ExcelSourceFolder == null) config.ExcelSourceFolder=AssetDatabase.LoadAssetAtPath<DefaultAsset>(VNProjectPaths.ExcelFolder);
            if (config.CsvOutputFolder == null) config.CsvOutputFolder=AssetDatabase.LoadAssetAtPath<DefaultAsset>(VNProjectPaths.ScriptsFolder);
        }
        string dir=config.GetExcelFolderPath(), output=config.GetCsvOutputPath();
        if (!Directory.Exists(dir) || !Directory.Exists(output)) throw new IOException("请选择有效的剧本路径。");
        EditorUtility.SetDirty(config);
        AssetDatabase.SaveAssetIfDirty(config);
        string name="VN_FirstScene";
        for(int i=1;ExcelToCsvConverter.FindUniqueWorkbook(dir,name)!=null || File.Exists(Path.Combine(output,name+".csv"));i++)
            name="VN_FirstScene_"+i;
        string book=Path.Combine(dir,name+".xlsx");
        string[] SampleRow(string id, string speaker, string text, string command = "")
        {
            var row = new string[14];
            row[0] = id;
            row[1] = speaker;
            row[8] = text;
            row[12] = command;
            return row;
        }

        WriteWorkbook(book, ScriptParser.WideHeader.Split(','),
            SampleRow("01", "", "石阶上，有张纸条在风里打着转。"),
            SampleRow("02", "纸条", "请替我向明天问好。", "wait(0.3) -> showDialogue(typewriter)&@Confirm:wait(0.2) -> nextline()"),
            SampleRow("03", "我", "好，明天见。"));
        ExcelToCsvConverter.ConvertFile(book,output);
        AssetDatabase.Refresh();
        string csv=ScriptFiles.Csv(book,output);
        VNAddressablesRegistrar.TryAutoRegister(csv,config.VNScriptResPath+"/"+name);
        bool playable = ScriptLaunch.Check(csv, "01", false, out string error);
        if (playable && string.IsNullOrWhiteSpace(config.DefaultScriptName))
        {
            config.DefaultScriptName=name;
            config.DefaultLineId="";
            EditorUtility.SetDirty(config);
            AssetDatabase.SaveAssetIfDirty(config);
        }
        VNovelizer.Editor.RowPerformanceEditor.RowPerfEditorWindow.OpenForRow(csv,"01");
        if (!playable)
            EditorUtility.DisplayDialog("已创建示例，尚未设置开局", error + "\n请完成初始化后在剧本管理器设为默认开局。", "确定");
    }

    internal static void WriteWorkbook(string path, params string[][] rows)
    {
        using var wb = new ClosedXML.Excel.XLWorkbook();
        var sheet = wb.AddWorksheet("Story");
        for (int i = 0; i < rows.Length; i++)
            for (int j = 0; j < rows[i].Length; j++)
                if (rows[i][j] != null) sheet.Cell(i + 1, j + 1).Value = rows[i][j];
        sheet.Column(9).Width = 44;
        sheet.Column(13).Width = 72;
        sheet.SheetView.Freeze(1, 2);
        wb.SaveAs(path);
    }

    internal static void EnsureSourceLocale()
    {
        string code = VNProjectConfig.TryGetInstance(out var cfg) && !string.IsNullOrWhiteSpace(cfg.SourceLocale)
            ? cfg.SourceLocale : "zh-Hans";
        VNLocaleBootstrapper.EnsureLocalesAndFallbacks(code, System.Array.Empty<string>());
    }

    private void SetupAll()
    {
        if (!VNDependencyBootstrap.IsReady) { VNDependencyBootstrap.ShowStatusWindow(); return; }
        int count = VNAddressablesRegistrar.SyncAll();
        bool triggered = HasTmp || EditorApplication.ExecuteMenuItem("Window/TextMeshPro/Import TMP Essential Resources");
        VNLocaleBootstrapper.EnsureLocalizationSettings();
        EnsureSourceLocale();
        bool restart=ConfigureInputSystemBoth();
        AssetDatabase.Refresh();
        _ready=count>0 && HasTmp && HasLocale && HasInput;
        _lastResult = $"本次登记 {count} 项。"+(_ready ? "基础组件已就绪。" : "请检查上面的未完成项。")+
            (!triggered ? "找不到 TMP 导入菜单。" : "")+(restart ? "请重启 Unity 以应用输入设置。" : "");
    }

    private static bool ConfigureInputSystemBoth()
    {
        string projectSettingsPath = Path.Combine(Application.dataPath, "..", "ProjectSettings", "ProjectSettings.asset");
        if (!File.Exists(projectSettingsPath))
        {
            Debug.LogWarning("[Setup] 找不到 ProjectSettings.asset");
            return false;
        }

        // 【Fix-3】优先走官方 SerializedObject API 修改（不会误伤文件内其他同名文本，
        // 也避免 Unity 运行中整体重写该文件造成冲突丢失）；API 不可用时才回退到文本替换。
        try
        {
            var assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset");
            if (assets != null && assets.Length > 0)
            {
                var so = new SerializedObject(assets[0]);
                var prop = so.FindProperty("activeInputHandler");
                if (prop != null)
                {
                    if (prop.intValue == 2)
                    {
                        Debug.Log("[Setup] Input System 已为 Both 模式，无需修改");
                        return false;
                    }
                    prop.intValue = 2;
                    so.ApplyModifiedProperties();
                    AssetDatabase.SaveAssets();
                    Debug.Log("[Setup] Input System 已切换为 Both 模式（需重启 Editor 生效）");
                    return true;
                }
            }
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[Setup] SerializedObject 修改 activeInputHandler 失败，回退文本替换: " + e.Message);
        }

        // 回退：文本替换（保留原逻辑，但限制为整字段精确匹配，降低误伤）
        string content = File.ReadAllText(projectSettingsPath);

        if (content.Contains("activeInputHandler: 2"))
        {
            Debug.Log("[Setup] Input System 已为 Both 模式，无需修改");
            return false;
        }

        if (content.Contains("activeInputHandler: 0"))
        {
            content = content.Replace("activeInputHandler: 0", "activeInputHandler: 2");
        }
        else if (content.Contains("activeInputHandler: 1"))
        {
            content = content.Replace("activeInputHandler: 1", "activeInputHandler: 2");
        }
        else
        {
            Debug.LogWarning("[Setup] ProjectSettings.asset 中未找到 activeInputHandler");
            return false;
        }

        File.WriteAllText(projectSettingsPath, content);
        Debug.Log("[Setup] Input System 已切换为 Both 模式（需重启 Editor 生效）");
        return true;
    }
}

[InitializeOnLoad]
public class AutoOpenWizard
{
    static AutoOpenWizard()
    {
        string projectKey = "VNovelizer_Setup_Shown:" + Application.dataPath;
        if (!Application.isBatchMode && !EditorPrefs.GetBool(projectKey, false))
        {
            EditorApplication.delayCall += () =>
            {
                if (!VNDependencyBootstrap.IsReady) return;
                VNovelizerSetup.ShowWindow();
                EditorPrefs.SetBool(projectKey, true);
            };
        }
    }
}
