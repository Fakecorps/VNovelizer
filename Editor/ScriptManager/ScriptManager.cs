using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEditor.UIElements;
using System.IO;
using System.Linq;
using System;
using VNovelizer.Editor.RowPerformanceEditor;
using System.Collections.Generic;

public class ScriptManagerWindow : EditorWindow
{
    private ListView scriptList;
    private MultiColumnListView previewTable;
    private Label statusLabel;

    private List<FileInfo> excelFiles = new List<FileInfo>();
    private string excelFolderPath;

    private FileInfo selectedFile;
    private Label resultLabel;
    private string _query = "";
    private bool _allColumns;
    private bool _missingConfig;
    private bool _refreshPending;

    private void OnEnable() => ScriptFiles.Changed += ScheduleRefresh;
    private void OnDisable() => ScriptFiles.Changed -= ScheduleRefresh;
    private void ScheduleRefresh()
    {
        if (_refreshPending || scriptList == null) return;
        _refreshPending = true;
        rootVisualElement.schedule.Execute(() =>
        {
            _refreshPending = false;
            RefreshList();
            ShowFailures();
        });
    }

    private void ShowFailures()
    {
        var errors = ScriptFiles.Failures.Where(pair => File.Exists(pair.Key) &&
            Path.GetFullPath(pair.Key).StartsWith(excelFolderPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList();
        resultLabel.text = errors.Count == 0 ? "" : string.Join("\n", errors.Select(pair =>
            Path.GetRelativePath(excelFolderPath,pair.Key) + " · " + pair.Value));
        resultLabel.style.display = errors.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
    }

    private void OnFocus()
    {
        if (_missingConfig && VNProjectConfig.TryGetInstance(out var c) &&
            Directory.Exists(c.GetExcelFolderPath()) && Directory.Exists(c.GetCsvOutputPath())) CreateGUI();
    }

    [MenuItem("VNovelizer/剧本管理器 (Script Manager)", false, 22)]
    public static void ShowWindow()
    {
        var wnd = GetWindow<ScriptManagerWindow>();
        wnd.titleContent = new GUIContent("剧本管理器");
        wnd.minSize = new Vector2(760, 480);
    }

    public void CreateGUI()
    {
        // 1. 初始化路径
        rootVisualElement.Clear();
        scriptList = null;
        _missingConfig = !VNProjectConfig.TryGetInstance(out var config) ||
            !Directory.Exists(config.GetExcelFolderPath()) || !Directory.Exists(config.GetCsvOutputPath());
        if (_missingConfig)
        {
            rootVisualElement.Add(new HelpBox("请先设置 Excel 源目录与 CSV 输出目录。若配置引用丢失，请先在项目设置中修复。",HelpBoxMessageType.Warning));
            rootVisualElement.Add(new Button(() => SettingsService.OpenProjectSettings("Project/VNovelizer")) {text="配置路径或修复旧配置"});
            rootVisualElement.Add(new Button(CreateGUI){text="重新检查"});
            rootVisualElement.Add(new Button(VNovelizerSetup.ShowWindow){text="打开向导或创建示例"});
            return;
        }
        excelFolderPath = Path.GetFullPath(config.GetExcelFolderPath());

        var root = rootVisualElement;
        root.style.backgroundColor = new Color(0.2f, 0.2f, 0.2f);

        var splitView = new TwoPaneSplitView(0, 350, TwoPaneSplitViewOrientation.Horizontal);
        root.Add(splitView);

        // ==========================
        //        左侧：文件列表
        // ==========================
        var leftPane = new VisualElement();

        // 工具栏
        var toolbar = new VisualElement();
        toolbar.style.flexDirection = FlexDirection.Row;
        toolbar.style.paddingTop = 5;
        toolbar.style.paddingBottom = 5;
        toolbar.style.paddingLeft = 5;
        toolbar.style.paddingRight = 5;

        var createBtn = new Button(CreateNewScript) { text = "新建", style = { flexGrow = 1 } };
        var convertBtn = new Button(ConvertScripts) { text = "全部转换", style = { width = 84, backgroundColor = new Color(0.2f, 0.5f, 0.2f) } };
        var refreshBtn = new Button(RefreshList) { text = "刷新", style = { width = 50 } };

        toolbar.Add(createBtn);
        toolbar.Add(convertBtn);
        toolbar.Add(refreshBtn);
        leftPane.Add(toolbar);
        var search = new ToolbarSearchField { value = _query };
        search.style.flexGrow = 0;
        search.style.width = Length.Percent(100);
        search.RegisterValueChangedCallback(e => { _query = e.newValue; RefreshList(); });
        leftPane.Add(search);
        var inspect = new Button(() =>
        {
            string backup = Path.GetFullPath("VNovelizerBackups");
            if (Directory.Exists(backup)) EditorUtility.RevealInFinder(backup);
            else ShowNotification(new GUIContent("还没有剧本备份"));
        }) {text="查看改名备份与回收站"};
        var backupActions = new VisualElement { style = { flexDirection = FlexDirection.Row } };
        inspect.style.flexGrow = 1;
        backupActions.Add(inspect);
        backupActions.Add(new Button(ScriptFiles.ShowRestoreMenu) { text = "恢复剧本…" });
        leftPane.Add(backupActions);

        // 列表
        scriptList = new ListView();
        scriptList.fixedItemHeight = 30;
        scriptList.makeItem = () =>
        {
            var row = new VisualElement() { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, paddingLeft = 5, height = 30 } };

            var icon = new Image() { style = { width = 16, height = 16, marginRight = 5 } };
            icon.image = EditorGUIUtility.IconContent("TextAsset Icon").image;

            var nameLabel = new Label() { name = "Name", style = { flexGrow = 1, unityTextAlign = TextAnchor.MiddleLeft } };

            var btnContainer = new VisualElement() { style = { flexDirection = FlexDirection.Row } };
            var renameBtn = new Button() { text = "改名", name = "Rename", style = { width = 36, height = 20 } };
            var playBtn = new Button() { text = "从头试玩", name = "Play", style = { width = 65, height = 20, backgroundColor = new Color(0.2f, 0.2f, 0.5f) } };
            var delBtn = new Button() { text = "移除", tooltip = "移入剧本回收站", name = "Delete", style = { width = 36, height = 20, backgroundColor = new Color(0.6f, 0.2f, 0.2f) } };

            btnContainer.Add(renameBtn);
            btnContainer.Add(playBtn);
            btnContainer.Add(delBtn);

            row.Add(icon);
            row.Add(nameLabel);
            row.Add(btnContainer);
            nameLabel.style.minWidth = 0;
            nameLabel.style.flexShrink = 1;
            nameLabel.style.overflow = Overflow.Hidden;
            nameLabel.style.textOverflow = TextOverflow.Ellipsis;
            btnContainer.style.flexShrink = 0;
            var review = new Button(() => {
                if (row.userData is FileInfo book) ScriptSyncWindow.Open(book.FullName, VNProjectConfig.Instance.GetCsvOutputPath());
            }) { text = "核对", tooltip = "查看 Excel、CSV 和同步基准，处理冲突" };
            btnContainer.Insert(0,review);
            playBtn.tooltip = "编辑模式先转换工作簿。运行时使用当前已导入的 CSV。";
            nameLabel.RegisterCallback<MouseDownEvent>(e =>
            {
                if (e.button == 0 && e.clickCount == 2 && row.userData is FileInfo current)
                    Application.OpenURL(current.FullName);
            });
            return row;
        };

        scriptList.bindItem = (element, index) =>
        {
            if (index < 0 || index >= excelFiles.Count) { element.userData = null; return; }
            var file = excelFiles[index];
            element.userData = file;
            var label = element.Q<Label>("Name");
            string path = Path.GetRelativePath(excelFolderPath,file.FullName);
            bool failed = ScriptFiles.Failures.TryGetValue(file.FullName,out string error);
            label.text = (failed ? "⚠ " : "") + path;
            label.tooltip = file.FullName + (failed ? "\n" + error : "\n双击打开 Excel");

            element.Q<Button>("Rename").clickable = new Clickable(() => RenameScript(file));
            element.Q<Button>("Play").clickable = new Clickable(() => QuickPlay(file));
            element.Q<Button>("Delete").clickable = new Clickable(() => DeleteScript(file));

            // 双击打开
        };
        scriptList.unbindItem = (element,index) => element.userData = null;

        scriptList.itemsSource = excelFiles;
        scriptList.style.flexGrow = 1;
        scriptList.selectionType = SelectionType.Single;
        scriptList.selectionChanged += OnSelectionChanged;

        leftPane.Add(scriptList);
        splitView.Add(leftPane);

        // ==========================
        //        右侧：内容预览
        // ==========================
        var rightPane = new VisualElement();
        rightPane.style.paddingLeft = 10;
        rightPane.style.paddingTop = 10;
        rightPane.style.paddingRight = 10;
        rightPane.style.paddingBottom = 10;

        var previewLabel = new Label("预览区域 (只读)") { style = { unityFontStyleAndWeight = FontStyle.Bold, marginBottom = 5 } };
        var controls = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
        controls.Add(previewLabel);
        var all = new Toggle("全部列"){ value = _allColumns };
        all.RegisterValueChangedCallback(e => { _allColumns = e.newValue; if(selectedFile != null) LoadPreview(selectedFile); });
        controls.Add(all);
        controls.Add(new Button(() =>
        {
            if (selectedFile == null) { ShowNotification(new GUIContent("请先选择剧本")); return; }
            if (!AutoExcelConverter.ForceConvertFile(selectedFile.FullName)) { ShowFailures(); return; }
            var cfg = VNProjectConfig.Instance;
            if (!ScriptLaunch.Check(ScriptFiles.Csv(selectedFile.FullName,cfg.GetCsvOutputPath()),"",true,out string error))
            { statusLabel.text = error; return; }
            Undo.RecordObject(cfg,"设置默认剧本");
            cfg.DefaultScriptName = Path.GetFileNameWithoutExtension(selectedFile.Name);
            cfg.DefaultLineId = "";
            EditorUtility.SetDirty(cfg);
            AssetDatabase.SaveAssetIfDirty(cfg);
            ShowNotification(new GUIContent("默认开局 · " + cfg.DefaultScriptName));
        }) {text="设为默认开局"});
        controls.Add(new Button(() => SettingsService.OpenProjectSettings("Project/VNovelizer")) {text="项目设置"});
        rightPane.Add(controls);
        resultLabel = new Label {style={color=new Color(1f,.7f,.42f),whiteSpace=WhiteSpace.Normal}};
        var results = new ScrollView {style={maxHeight=90}};
        results.Add(resultLabel);
        rightPane.Add(results);
        ShowFailures();

        statusLabel = new Label("就绪") { style = { minHeight = 22, whiteSpace = WhiteSpace.Normal } };
        rightPane.Add(statusLabel);

        previewTable = new MultiColumnListView();
        previewTable.style.flexGrow = 1;
        previewTable.showAlternatingRowBackgrounds = AlternatingRowBackground.All;

        rightPane.Add(previewTable);
        splitView.Add(rightPane);

        RefreshList();
    }

    /// <summary>
    /// 双击预览行 → 打开「行演出编辑器」编辑该行的 Command 列。
    ///
    /// 共用三方合并，确保编辑目标与选中的源表一致。
    /// </summary>
    private void OnPreviewRowChosen(System.Collections.Generic.IEnumerable<object> chosen)
    {
        if (selectedFile == null) return;

        List<string> row = null;
        foreach (var item in chosen) { row = item as List<string>; break; }
        if (row == null || row.Count == 0) return;

        string lineId = row[0];
        if (string.IsNullOrWhiteSpace(lineId)) return;

        if (!EditorApplication.isPlaying && !AutoExcelConverter.ForceConvertFile(selectedFile.FullName))
        {
            statusLabel.text = "无法同步预览，请核对差异或修复表头后重试。";
            ShowFailures();
            return;
        }
        string csvPath = ScriptFiles.Csv(selectedFile.FullName, VNProjectConfig.Instance.GetCsvOutputPath());
        RowPerfEditorWindow.OpenForRow(csvPath, lineId);
    }

    private void RefreshList()
    {
        if (!Directory.Exists(excelFolderPath)) return;

        string selected = selectedFile?.FullName;
        excelFiles = ScriptFiles.Books(excelFolderPath)
            .Where(p => Path.GetRelativePath(excelFolderPath,p).IndexOf(_query ?? "",StringComparison.OrdinalIgnoreCase)>=0)
            .Select(p => new FileInfo(p)).ToList();
        int index = excelFiles.FindIndex(f => ScriptFiles.Paths.Equals(f.FullName,selected));
        scriptList.ClearSelection();
        scriptList.itemsSource = excelFiles;
        scriptList.Rebuild();
        if (index >= 0) scriptList.SetSelection(index);
        else
        {
            selectedFile = null;
            previewTable.itemsSource = null;
            previewTable.columns.Clear();
            statusLabel.text = excelFiles.Count == 0 ? "没有匹配的剧本，可新建或调整搜索。" : $"共 {excelFiles.Count} 个剧本，选择后预览";
        }
        ShowFailures();
    }

    private void OnSelectionChanged(IEnumerable<object> selection)
    {
        foreach (var item in selection)
        {
            selectedFile = item as FileInfo;
            if (selectedFile != null) LoadPreview(selectedFile);
            break;
        }
    }

    private void LoadPreview(FileInfo file)
    {
        previewTable.columns.Clear();
        previewTable.itemsSource = null;
        try
        {
            var book = new ExcelToCsvConverter.Book(file.FullName);
            var headers = book.Rows[0].ToList();
            int command = book.Command;
            var tableData = book.Rows.Skip(1).Where(r => !ScriptParser.IsBlankRow(r)).Select(r => r.ToList()).ToList();
            var csv = ScriptFiles.Csv(file.FullName, VNProjectConfig.Instance.GetCsvOutputPath());
            var state = "尚未转换";
            var differences = new HashSet<string>();
            if (File.Exists(csv))
            {
                var doc = new RowScriptDocument(csv);
                foreach (var row in doc.Rows)
                {
                    string id = row[0].Trim();
                    if (!book.ById.TryGetValue(id, out int i) || row[doc.CommandIndex] != book.Rows[i][command])
                        differences.Add(id);
                }
                var known = new HashSet<string>(doc.Rows.Select(row => row[0].Trim()));
                foreach (var id in book.ById.Keys) if (!known.Contains(id)) differences.Add(id);
                state = differences.Count == 0 ? "命令已同步" : $"有 {differences.Count} 行不同，点「核对」";
            }
            var order = _allColumns ? Enumerable.Range(0,headers.Count) : new[]{0,1,command-4,command};
            foreach (int c in order)
            {
                string headerName = headers[c];
                if (string.IsNullOrEmpty(headerName)) headerName = $"Col {c}";

                var col = new Column { name = headerName, title = headerName, width = c == 0 ? 87 : c == 1 ? 98 : c == command - 4 ? 244 : c == command ? 230 : 100 };

                int colIndex = c;
                col.makeCell = () => new Label();
                col.bindCell = (e, i) =>
                {
                    if (previewTable.itemsSource == null || i >= previewTable.itemsSource.Count) return;
                    var rowData = (List<string>)previewTable.itemsSource[i];
                    var label = e as Label;
                    label.text = (colIndex == 0 && differences.Contains(rowData[0].Trim()) ? "⚠ " : "") + rowData[colIndex];

                    // Command 列：提示可双击进入行演出编辑器（图形化编排）
                    label.tooltip = label.text;
                    bool isCommandColumn = headerName.IndexOf("command",
                        System.StringComparison.OrdinalIgnoreCase) >= 0;
                    if (isCommandColumn)
                    {
                        label.tooltip = label.text + "\n双击本行任意单元格可打开「行演出编辑器」以图形方式编排命令。\n" +
                                        "两边都改过时，请点击「核对」选择保留的版本。";
                        label.style.color = new Color(0.6f, 0.78f, 0.95f);
                    }
                };
                previewTable.columns.Add(col);
            }

            previewTable.itemsSource = tableData;
            previewTable.Rebuild();
            statusLabel.text = $"{file.Name} · {state} · 双击行同步并编辑";

            // 双击预览行 → 打开该行的行演出编辑器（图形化编排 Command 列）
            previewTable.itemsChosen -= OnPreviewRowChosen;
            previewTable.itemsChosen += OnPreviewRowChosen;
        }
        catch (System.Exception e)
        {
            // 【Fix-51】展示真实异常而非一律误导为"文件被占用"（如编码提供程序缺失、格式损坏等）
            Debug.LogError($"预览失败: {e.Message}");
            statusLabel.text = $"预览失败：{e.Message}";
        }
    }

    /// <summary>
    /// 剧本模板路径：包内模板（Editor/Templates）优先——新流程不再要求复制到 Assets；
    /// 旧版已复制到项目的模板仍可用（兜底）。
    /// </summary>
    private static string GetScriptTemplatePath()
    {
        var packageInfo = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(ScriptManagerWindow).Assembly);
        if (packageInfo != null && !string.IsNullOrEmpty(packageInfo.resolvedPath))
        {
            string packageTemplate = Path.Combine(packageInfo.resolvedPath, "Editor/Templates/ScriptTemplate.xlsx");
            if (File.Exists(packageTemplate)) return packageTemplate;
        }
        return "Assets/Resources/VNovelizerRes/ExcelVNScripts/Templates/ScriptTemplate.xlsx";
    }

    private void CreateNewScript()
    {
        string templatePath = GetScriptTemplatePath();
        if (!File.Exists(templatePath))
        {
            EditorUtility.DisplayDialog("错误", $"找不到模板文件：{templatePath}\n请创建模板。", "确定");
            return;
        }

        string path = EditorUtility.SaveFilePanel("新建剧本", excelFolderPath, "NewChapter", "xlsx");
        if (string.IsNullOrEmpty(path)) return;

        string scriptName = Path.GetFileNameWithoutExtension(path);
        if (!Path.GetFullPath(path).StartsWith(excelFolderPath+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
        {
            EditorUtility.DisplayDialog("新建剧本","请选择 Excel 源目录或其子目录。","好");
            return;
        }

        try
        {
            if (ExcelToCsvConverter.FindUniqueWorkbook(excelFolderPath,scriptName)!=null ||
                File.Exists(ScriptFiles.Csv(path, VNProjectConfig.Instance.GetCsvOutputPath())))
                throw new IOException("存在同名剧本，请换一个名称。");
            File.Copy(templatePath, path);
            RefreshList();

            // 【本地化重构 P1】新建剧本不再准备 StringTable——翻译表模板在
            // Excel → CSV 转换时由 VNTranslationTemplateGenerator 自动生成，
            // 聚合由 AssetPostprocessor 全自动完成。

            statusLabel.text = $"已创建：{Path.GetFileName(path)}";
            Application.OpenURL(path);
        }
        catch (System.Exception e)
        {
            Debug.LogError($"创建失败: {e.Message}");
        }
    }

    private void RenameScript(FileInfo file) =>
        RenamePopup.Show(file.Name, name => ChangeFile(file,name));

    private void DeleteScript(FileInfo file) => ChangeFile(file,null);

    private void ChangeFile(FileInfo file, string name)
    {
        try { ScriptFiles.Change(file,name); RefreshList(); }
        catch (Exception e) { EditorUtility.DisplayDialog("操作未完成", e.Message, "确定"); }
    }

    private void ConvertScripts()
    {
        bool ok = ExcelToCsvConverter.TryConvertAllExcelFiles();
        RefreshList();
        ShowNotification(new GUIContent(ok ? "转换完成" : "部分剧本未转换，见失败清单"));
        statusLabel.text = ok ? "全部转换完成" : "部分转换失败 · 可在对应剧本旁点「核对」";
    }

    private void QuickPlay(FileInfo file)
    {
        string scriptName = Path.GetFileNameWithoutExtension(file.Name);

        // 【修复 2026-09-10】试玩前强制把该剧本 Excel 同步为 CSV。
        // 自动转换是 2 秒轮询且 Play 模式下挂起——保存 Excel 后立刻点试玩时轮询尚未触发，
        // 运行时只会读到旧 CSV（表现：剧本已把 happy 改成 shy，运行仍报 happy 不存在）。
        if (!EditorApplication.isPlaying && !AutoExcelConverter.ForceConvertFile(file.FullName))
        {
            statusLabel.text = "转换失败，已取消试玩。请查看控制台。";
            return;
        }

        if (!ScriptLaunch.TryRun(ScriptFiles.Csv(file.FullName,VNProjectConfig.Instance.GetCsvOutputPath()), "", out string message))
            statusLabel.text = message;
        else statusLabel.text = $"从头试玩 · {scriptName}";
    }
}

public class RenamePopup : EditorWindow
{
    private string fileName;
    private System.Action<string> onConfirm;

    public static void Show(string currentName, System.Action<string> callback)
    {
        var win = GetWindow<RenamePopup>(true, "重命名", true);
        win.fileName = currentName;
        win.onConfirm = callback;
        win.minSize = new Vector2(300, 80);
        win.maxSize = new Vector2(300, 80);
        win.ShowUtility();
    }

    private void OnGUI()
    {
        EditorGUILayout.Space(10);
        fileName = EditorGUILayout.TextField("新文件名:", fileName);
        EditorGUILayout.Space(10);
        if (GUILayout.Button("确定"))
        {
            onConfirm?.Invoke(fileName);
            Close();
        }
    }
}