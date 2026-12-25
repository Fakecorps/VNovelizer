using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using VNovelizer.Core.API;
using VNovelizer.Core.Commands;
using VNovelizer.Core.Commands.Chain;
using VNovelizer.Core.Commands.Meta;
using VNovelizer.Core.Diagnostics;

namespace VNovelizer.Editor.RowPerformanceEditor
{
    /// <summary>
    /// 行演出编辑器主窗口：四栏布局（命令面板 · 画布 · 命令链文本 · 节点检查器）。
    ///
    /// <para>
    /// <b>2026-08-28 改造</b>：原三栏改为四栏 —— 命令链文本编辑器从右侧 Inspector 的
    /// 「文本」页签拆出，独立成第三列，给文本编辑留足视高；并支持与节点图实时
    /// 双向联动（防抖 200ms，避免每 keystroke 都触发全链路解析）。
    /// </para>
    ///
    /// <para>
    /// <b>保存链路</b>（任一环失败即阻断，不写坏 CSV）：
    /// </para>
    /// <code>
    /// 图 → ChainGraphValidator（致命错误阻断）
    ///    → GraphToAst（SP 分解）
    ///    → ChainSerializer.SerializeAndVerify（含 ChainParser 反解析比对）
    ///    → 原子写 CSV（临时文件 + File.Replace）
    ///    → 镜像写回 Excel（ClosedXML，该行 Command 列即时同步，见 ExcelToCsvConverter.MirrorRowCommandBackToExcel）
    /// </code>
    /// </summary>
    public class RowPerfEditorWindow : EditorWindow
    {
        /// <summary>EditorPrefs 键前缀（栏宽持久化）。</summary>
        private const string PrefsKey = "VNovelizer.RowPerfEditor.Layout";

        // ---- 数据 ----
        // [SerializeField] 让 Unity 在 Domain Reload（Play 模式切换触发的程序集重载）
        // 时自动序列化与恢复——这是 ScriptableObject 基类（EditorWindow 继承自它）的内置机制，
        // 比 EditorPrefs 更原生可靠。窗口关闭后这些字段不持久化（符合「关闭即重置」的预期）。
        [SerializeField] private string _csvPath;
        [SerializeField] private int _currentRowIndex = -1;
        private string _scriptName;
        // _rows 不能用 [SerializeField]——CsvRow 是私有嵌套类，Unity 不可序列化；保留为运行时数据，
        // 在 CreateGUI 中通过 LoadCsv(_csvPath) 重建。
        private List<CsvRow> _rows = new List<CsvRow>();
        private bool _isDirty;
        private string _textParseError;
        private bool _lastSaveSucceeded;
        private string _savedCommand;
        [SerializeField] private string _reloadDraftText;
        [SerializeField] private string _reloadDraftRowId;
        [SerializeField] private string _reloadDraftCsvPath;
        [SerializeField] private string _reloadSavedCommand;
        [SerializeField] private string _reloadEntryGraph;
        [SerializeField] private string _reloadConfirmGraph;
        [SerializeField] private string _reloadUnassignedGraph;
        [SerializeField] private bool _reloadSyntheticTemplate;

        /// <summary>【Fix-50】进 Play 时跳过镜像写回、退出 Play 后补写的挂起标记</summary>
        [Serializable]
        private sealed class PendingMirror
        {
            public string Path, Id, Command;
        }

        [SerializeField] private List<PendingMirror> _mirrors = new List<PendingMirror>();
        [SerializeField] private string _reloadCommand;
        [SerializeField] private string _reloadHeader;
        [SerializeField] private string _recoveryText;
        private string _header;
        private readonly Dictionary<string, int> _rowIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        private bool _positionsDirty;
        private Button _undoButton, _redoButton, _nextLineButton, _recoveryButton, _retryButton;
        private string _entryDisplay, _confirmDisplay;
        private bool _draftLocked;
        private readonly Dictionary<ChainGraphNode, int> _offsets = new Dictionary<ChainGraphNode, int>();

        /// <summary>
        /// 当前 EntryGraph 是否为视图合成的模板图（Normal/Enhanced 行展开的系统命令节点）。
        /// 为 true 且用户未编辑（!_isDirty）时，保存跳过序列化——不把合成模板写进 Command 列。
        /// </summary>
        private bool _syntheticTemplate;

        /// <summary>
        /// Undo/Redo 重建进行中（防重入）——期间的图变更事件全部忽略，
        /// 防止用户并发操作（拖动/连线）与 Rebuild 竞态污染撤销结果。
        /// </summary>
        private bool _isRestoring;

        /// <summary>
        /// 拖动手势开始时暂存的「移动前」快照——手势真正产生移动时才压栈
        /// （纯点击不占撤销位），见 <see cref="HandleNodeDragGestureStarted"/>。
        /// </summary>
        private GraphUndoStack.Snapshot _pendingDragSnapshot;
        private bool _dragMoved;

        /// <summary>
        /// R13：拖动结束后的位置落盘防抖（约 1 秒）——布局是用户核心资产，
        /// 即使直接关窗口也不丢。切行/保存等既有时机不受影响。
        /// </summary>
        private IVisualElementScheduledItem _posSaveDebounce;

        /// <summary>连续粘贴的落点递进计数（每次粘贴偏移一点，避免叠在同一位置）。</summary>
        private int _pasteCount;

        // ---- 组件 ----
        private RowGraphView _graphView;
        private CommandPalette _palette;
        private TextChainEditor _textChain;
        private InspectorBuilder _inspector;
        private readonly GraphUndoStack _undoStack = new GraphUndoStack();

        /// <summary>R11：当前选中的 choice 节点（Inspector 选项面板的目标；null = 未选中 choice）。</summary>
        private ChoiceNodeView _selectedChoiceView;

        // ---- UI 引用 ----
        private Label _lineSummary;
        private Button _runButton, _reviewButton, _summaryButton, _reloadButton;
        private bool _expandedSummary;

        internal static void AfterConversion(string csv, bool reviewed)
        {
            string full = Path.GetFullPath(csv);
            foreach (var win in Resources.FindObjectsOfTypeAll<RowPerfEditorWindow>())
            {
                bool Same(string path) => !string.IsNullOrEmpty(path) && ScriptFiles.Paths.Equals(full, Path.GetFullPath(path));
                bool cleared = win._mirrors.RemoveAll(item => Same(item.Path)) > 0;
                if (cleared && win._retryButton != null) win.ShowMirrorStatus();
                if ((reviewed || cleared) && Same(win._csvPath) && win._lineIdField != null && !win._isDirty && !win._draftLocked)
                    win.ReloadScript();
            }
        }

        internal static void CheckFileOperation(string csv)
        {
            foreach (var win in Resources.FindObjectsOfTypeAll<RowPerfEditorWindow>())
            {
                bool Same(string p) => !string.IsNullOrEmpty(p) && ScriptFiles.Paths.Equals(Path.GetFullPath(p), Path.GetFullPath(csv));
                if (win._mirrors.Exists(item => Same(item.Path)) || Same(win._csvPath) && (win._isDirty || win._draftLocked))
                    throw new IOException("该剧本有草稿或 Excel 待回写，请先保存或核对。");
                if (Same(win._csvPath)) win.SavePositionsOnly(win.CurrentRow);
            }
        }

        internal static void AfterFileOperation(string before, string after)
        {
            foreach (var win in Resources.FindObjectsOfTypeAll<RowPerfEditorWindow>())
            {
                if (string.IsNullOrEmpty(win._csvPath) || !ScriptFiles.Paths.Equals(Path.GetFullPath(before),Path.GetFullPath(win._csvPath))) continue;
                var id = win.CurrentRow?.Id;
                win._positionsDirty = false;
                win._csvPath = null;
                win._rows.Clear();
                win._rowIndex.Clear();
                win.ResetRowContext();
                if (after != null && win.TryLoadCsv(after) && win._rows.Count > 0)
                    win.SelectRow(id != null && win._rowIndex.TryGetValue(id,out int i) ? i : 0);
                else win.RefreshAll();
            }
        }

        private void ResetRowContext()
        {
            _textChain?.CancelPending();
            _posSaveDebounce?.Pause();
            _pendingDragSnapshot = null;
            _dragMoved = _positionsDirty = false;
            _currentRowIndex = -1;
            _isDirty = hasUnsavedChanges = false;
            _savedCommand = _textParseError = null;
            _draftLocked = false;
            _undoStack.Clear();
            _lineIdField.SetValueWithoutNotify("");
            _statusUndo.text = "";
            _lineSummary.tooltip = _statusChain.tooltip = "";
            _offsets.Clear();
            _runButton.SetEnabled(false);
        }

        private void ReloadScript()
        {
            string id = CurrentRow?.Id;
            if (string.IsNullOrEmpty(_csvPath)) { ShowScriptPicker(); return; }
            if (TryLoadCsv(_csvPath) && _rows.Count > 0)
                SelectRow(id != null && _rowIndex.TryGetValue(id, out var index) ? index : 0);
        }
        private Label _formBadge;
        private Label _statusForm;
        private Label _statusValidation;
        private Label _statusUndo;
        private Label _statusChain;
        private Label _runtimeBadge;

        /// <summary>命令链文本侧边栏整列容器（含分隔条）—— 工具栏一键折叠/展开。</summary>
        private VisualElement _textChainColumn;
        private VisualElement _paletteColumn;
        private VisualElement _paletteDivider;
        private VisualElement _textDivider;
        private VisualElement _inspectorColumn;
        private VisualElement _inspectorDivider;
        private Button _viewModeButton;
        private const string PrefsKeyViewMode = "VNovelizer.RowPerfEditor.ViewMode";

        /// <summary>折叠按钮引用（切换时更新图标与 tooltip）。</summary>
        private Button _toggleTextChainButton;

        /// <summary>EditorPrefs 键：命令链文本侧边栏折叠状态（会话间持久化）。</summary>
        private const string PrefsKeyTextChainCollapsed = "VNovelizer.RowPerfEditor.TextChainCollapsed";
        private TextField _lineIdField;
        private Button _saveButton;
        private Button _resetButton;

        // ---- 校验状态 ----
        private ChainGraphValidationResult _entryValidation;
        private ChainGraphValidationResult _confirmValidation;

        // ---- R10 运行时监听器状态 ----
        /// <summary>上次已消费的运行时状态版本（脏检查，避免每帧重建 UI）。</summary>
        private long _lastDebugVersion = -1;

        /// <summary>上次跟随的运行时行 ID（行变化才翻页）。</summary>
        private string _followedRuntimeLineId = "";

        /// <summary>运行时文本染色/节点状态是否已应用（版本变化时刷新）。</summary>
        private bool _runtimeVisualsDirty = true;

        /// <summary>上一帧是否处于 Play（用于退出 Play 时一次性清理运行态视觉）。</summary>
        private bool _wasPlaying = false;

        /// <summary>CSV 的一行（只保留编辑器需要的字段 + 原始整行用于写回）</summary>
        private class CsvRow
        {
            public string Id;
            public string Speaker;
            public string HeadProfile;
            public string CharLeft;
            public string CharMidLeft;
            public string CharMid;
            public string CharMidRight;
            public string CharRight;
            public string Text;
            public string Background;
            public string Bgm;
            public string Voice;
            public string Command;        // 完整 Command 列（含 @Confirm: 段）

        }

        // ==================== 打开入口 ====================

        [MenuItem("VNovelizer/行演出编辑器 (Row Performance Editor)", false, 210)]
        public static void Open()
        {
            var win = GetWindow<RowPerfEditorWindow>("行演出编辑器");
            win.minSize = new Vector2(1080, 560);
            win.Show();
        }

        /// <summary>从剧本管理器双击 Command 单元格打开，直达指定行。</summary>
        public static void OpenForRow(string csvPath, string lineId)
        {
            var win = GetWindow<RowPerfEditorWindow>("行演出编辑器");
            win.minSize = new Vector2(1080, 560);
            win.Show();
            if (win.TryLoadCsv(csvPath))
            {
                win.GotoLineId(lineId);
                if (win.CurrentRow == null && win._rows.Count > 0) win.SelectRow(0);
            }
        }

        // ==================== 生命周期 ====================

        private void CreateGUI()
        {
            saveChangesMessage = "行演出命令有未保存的修改，关闭窗口前是否保存？";
            var root = rootVisualElement;
            root.AddToClassList("vn-root");

            var uss = AssetDatabase.LoadAssetAtPath<StyleSheet>(FindStyleSheetPath());
            if (uss != null) root.styleSheets.Add(uss);

            BuildToolbar(root);

            var main = new VisualElement();
            main.AddToClassList("vn-main");
            root.Add(main);

            _paletteColumn = new VisualElement();
            main.Add(_paletteColumn);
            _palette = new CommandPalette(_paletteColumn);
            _palette.OnRequestCreateNode += (cmd, pos) => HandleCreateNode(cmd, false, pos);
            _palette.OnRequestCreateForkJoin += HandleCreateForkJoin;

            // 2026-08-31：命令面板 / 画布之间的可拖拽分隔条
            _paletteDivider = new VnColumnResizer(_paletteColumn, 160f, 520f,
                invert: false, prefsKey: PrefsKey + ".PaletteW", defaultWidth: 230f);
            main.Add(_paletteDivider);

            _graphView = new RowGraphView();
            _graphView.style.flexGrow = 1;
            _graphView.OnGraphChanged += HandleGraphChanged;
            _graphView.OnNodesMoved += HandleNodesMoved;
            _graphView.OnNodeDragGestureStarted += HandleNodeDragGestureStarted;
            _graphView.OnNodeDragGestureFinished += FinishNodeDragGesture;
            _graphView.OnRequestPromotion += HandlePromotionRequest;
            _graphView.OnRequestCreateNodeAt += (cmd, pos) => HandleCreateNode(cmd, false, pos);
            _graphView.OnPositionsRelayouted += HandlePositionsRelayouted;
            main.Add(_graphView);

            // 2026-08-28：中间右列 · 命令链文本编辑器（独立成列，不再挤在 Inspector Tab 内）
            // 2026-09-07：外加 .vn-textchain-column 容器，便于工具栏一键折叠/展开（窗口变窄时画布占满空间）
            _textChainColumn = new VisualElement();
            _textChainColumn.AddToClassList("vn-textchain-column");
            var textChainRoot = new VisualElement();
            // 外层列宽由 VnColumnResizer 控制（改 _textChainColumn.style.width），
            // 内层 textChainRoot 必须用 flexGrow=1 自动填满——否则外层会按内容收缩导致内层极窄
            textChainRoot.style.flexGrow = 1;
            textChainRoot.style.flexShrink = 1;
            textChainRoot.style.minHeight = 0;
            textChainRoot.style.minWidth = 0;
            _textChainColumn.Add(textChainRoot);

            // 分隔条绑外层：拖动时改 _textChainColumn 宽度；invert=true（分隔条在列左侧）。
            // 关键：resizer 必须作为 main 的直接子元素（与 palette/inspector resizer 同结构），
            // 否则 resizer 内部的 panel.visualTree 事件挂载行为不一致会导致拖不动。
            _textDivider = new VnColumnResizer(_textChainColumn, 240f, 760f,
                invert: true, prefsKey: PrefsKey + ".TextW", defaultWidth: 360f);
            main.Add(_textDivider);
            main.Add(_textChainColumn);

            _textChain = new TextChainEditor(textChainRoot);
            _textChain.OnCommit += CommitText;
            _textChain.OnDraftChanged += () =>
            {
                if (EditorApplication.isPlaying) return;
                _isDirty = hasUnsavedChanges = true;
                SetDraftLock(true);
                _statusValidation.text = "正在编辑…";
                _statusChain.text = "";
            };
            _textChain.OnCommandSelected += (confirm, position) =>
            {
                foreach (var node in (confirm ? _graphView.ConfirmGraph : _graphView.EntryGraph).Nodes)
                {
                    if (!_offsets.TryGetValue(node, out int p) || p != position) continue;
                    _graphView.FocusNode(confirm, node.Id, false);
                    break;
                }
            };
            _inspectorColumn = new VisualElement();

            // 分隔条在 inspector 左侧 → invert
            _inspectorDivider = new VnColumnResizer(_inspectorColumn, 200f, 620f,
                invert: true, prefsKey: PrefsKey + ".InspectorW", defaultWidth: 284f);
            main.Add(_inspectorDivider);
            main.Add(_inspectorColumn);

            _inspector = new InspectorBuilder(_inspectorColumn);
            _inspector.OnValueChanged += HandleGraphChanged;
            _inspector.OnRequestJumpToColumn += HandleJumpToColumn;
            _inspector.CurrentScriptNameProvider = () => _scriptName;

            // R11：choice 选项面板交互（新增 / 级联删除 / 选项链只读预览）
            _inspector.OnRequestAddChoiceOption += HandleAddChoiceOption;
            _inspector.OnRequestRemoveChoiceOption += HandleRemoveChoiceOption;
            _inspector.ChoiceChainPreviewProvider = GetChoiceChainPreview;

            // 先订阅 _graphView 事件再初始化显示——避免初始化 Show 期间
            // 因事件竞态而错过初次选中通知
            _graphView.OnNodeSelected += node =>
            {
                _selectedChoiceView = node as ChoiceNodeView; // R11：Inspector 选项预览需要
                _inspector.Show(node);
                int offset = node?.Data != null && _offsets.TryGetValue(node.Data, out int pos) ? pos : -1;
                _textChain.SetSelectedOffset(node?.IsConfirmChain ?? false, offset);
            };

            BuildStatusBar(root);

            root.RegisterCallback<KeyDownEvent>(HandleShortcuts);
            root.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.actionKey && e.keyCode == KeyCode.S && !EditorApplication.isPlaying)
                {
                    e.PreventDefault();
                    e.StopImmediatePropagation();
                    SaveCurrentRow();
                }
            }, TrickleDown.TrickleDown);

            // 保留 Ctrl+Space 的 TrickleDown PreventDefault：Ctrl+Space 是 Windows
            // 输入法切换快捷键，PreventDefault 阻止 UIToolkit 把它当默认字符处理
            // （避免被当成空格插入到文本）。VnCodeEditorIMGUI 已检测 !e.control 不
            // 把 Ctrl+Space 当可打印字符处理，但 root 级别兜底确保万无一失。
            // 同时 VnCodeEditorIMGUI 启用 IME（Input.imeCompositionMode = On）后，
            // IMM/TSF 层会正确处理 Ctrl+Space 触发输入法切换。
            root.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Space && (e.ctrlKey || e.commandKey))
                    e.PreventDefault();
            }, TrickleDown.TrickleDown);

            // R10：运行时监听器（帧轮询 VNRuntimeDebugState + 双击重播 + 进 Play 自动保存）
            _graphView.OnNodeDoubleClicked += HandleNodeDoubleClicked;
            _textChain.OnCommandDoubleClicked += HandleTextDoubleClicked;
            EditorApplication.update += OnEditorUpdate;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            _followedRuntimeLineId = "";
            _runtimeVisualsDirty = true;

            if (string.IsNullOrEmpty(_csvPath)) TryAutoSelectScript();
            else RestoreSessionAfterReload();

            ApplyViewMode();
        }

        /// <summary>
        /// Domain Reload（Play 模式切换触发的程序集重载）后从 <c>[SerializeField]</c> 字段
        /// 恢复会话。<see cref="LoadCsv"/> 内部会把 <c>_currentRowIndex</c> 重置为 -1，
        /// 因此先备份再恢复——否则刚被 Unity 序列化保留下来的索引会被 LoadCsv 抹掉。
        /// 文件被删时回退到自动选择。
        /// </summary>
        private void RestoreSessionAfterReload()
        {
            int savedIndex = _currentRowIndex;
            bool draft = !string.IsNullOrEmpty(_reloadDraftRowId) && _reloadDraftText != null &&
                string.Equals(_reloadDraftCsvPath, _csvPath, StringComparison.OrdinalIgnoreCase);
            if (!TryLoadCsv(_csvPath))
            {
                if (draft) KeepRecovery();
                return;
            }
            if (draft && _rowIndex.TryGetValue(_reloadDraftRowId, out int index))
                SelectRow(index);
            else if (_rows.Count > 0)
                SelectRow(Mathf.Clamp(savedIndex, 0, _rows.Count - 1));

            if (draft && CurrentRow?.Id == _reloadDraftRowId && _reloadHeader == _header)
            {
                CurrentRow.Command = _reloadCommand ?? _reloadSavedCommand;
                if (_reloadEntryGraph != null && _reloadConfirmGraph != null)
                {
                    _graphView.Rebuild(ChainGraphDumper.Restore(_reloadEntryGraph),
                        ChainGraphDumper.Restore(_reloadConfirmGraph),
                        GraphPosStore.LoadPositions(_csvPath, CurrentRow.Id),
                        templateCollapsed: false, showTemplate: false, frameAll: false,
                        unassignedGraph: ChainGraphDumper.Restore(_reloadUnassignedGraph));
                    _syntheticTemplate = _reloadSyntheticTemplate;
                }
                _savedCommand = _reloadSavedCommand;
                _textChain?.RestoreDraft(_reloadDraftText);
                _textChain?.Flush();
                _isDirty = true;
                _undoStack.Clear();
                PushUndoSnapshot("恢复草稿");
                Validate();
                UpdateHeaderAndStatus();
                ShowNotification(new GUIContent("已恢复脚本重载前的未保存命令草稿"));
            }
            else if (draft) KeepRecovery();
            _reloadDraftRowId = null;
            _reloadDraftText = null;
            _reloadSavedCommand = null;
            _reloadEntryGraph = null;
            _reloadConfirmGraph = null;
            _reloadUnassignedGraph = null;
        }

        /// <summary>注销全局订阅（窗口关闭 / Domain Reload 时 Unity 调用）。</summary>
        private void KeepRecovery()
        {
            _recoveryText = _reloadDraftText;
            _recoveryButton.style.display = DisplayStyle.Flex;
            ShowNotification(new GUIContent("原行或表头已变更，请用“复制草稿”取回文本"));
        }

        private void OnDisable()
        {
            _textChain?.CancelPending();
            _reloadHeader = _header;
            _reloadCommand = CurrentRow?.Command;
            _reloadDraftText = _isDirty ? _textChain?.GetFullText() : null;
            _reloadDraftRowId = _isDirty ? CurrentRow?.Id : null;
            _reloadDraftCsvPath = _isDirty ? _csvPath : null;
            _reloadSavedCommand = _isDirty ? _savedCommand : null;
            _reloadEntryGraph = _isDirty && _graphView != null
                ? ChainGraphDumper.Dump(_graphView.EntryGraph) : null;
            _reloadConfirmGraph = _isDirty && _graphView != null
                ? ChainGraphDumper.Dump(_graphView.ConfirmGraph) : null;
            _reloadUnassignedGraph = _isDirty && _graphView != null
                ? ChainGraphDumper.Dump(_graphView.UnassignedGraph) : null;
            _reloadSyntheticTemplate = _syntheticTemplate;
            EditorApplication.update -= OnEditorUpdate;
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            SavePositionsOnly(CurrentRow);
        }

        public override void SaveChanges()
        {
            SaveCurrentRow();
            if (_lastSaveSucceeded) base.SaveChanges();
        }

        public override void DiscardChanges()
        {
            if (CurrentRow != null) CurrentRow.Command = _savedCommand;
            _isDirty = false;
            _textParseError = null;
            base.DiscardChanges();
        }

        // ==================== R10 运行时控制器/监听器 ====================

        /// <summary>
        /// 帧轮询：Play 模式下读取 <see cref="VNRuntimeDebugState"/>——
        /// ① 运行时行 ID 变化 → 编辑器跟随翻页（含跨剧本跟随）；
        /// ② 状态版本变化 → 节点三态/指针 + 文本编辑器染色刷新；
        /// ③ 编辑器只读锁定的 UI 状态同步。
        /// </summary>
        private void OnEditorUpdate()
        {
            if (!EditorApplication.isPlaying)
            {
                if (_wasPlaying)
                {
                    // 刚退出 Play：清空运行态视觉 + 解锁编辑（含文本编辑器重播模式复位）
                    _wasPlaying = false;
                    _runtimeVisualsDirty = false;
                    _lastDebugVersion = -1;
                    _followedRuntimeLineId = "";
                    ApplyRuntimeVisualStates(null);
                    _textChain?.SetRuntimeReplayMode(CurrentRow == null);
                    SetDraftLock(CurrentRow == null || !_textChain.CanEditGraph);
                    ShowMirrorStatus();
                    Validate();
                    UpdateHeaderAndStatus();
                    if (_runtimeBadge != null) _runtimeBadge.text = "";
                }
                return;
            }
            _wasPlaying = true;

            // ① 行跟随（运行时行 ID 变化）
            string rtLineId = VNRuntimeDebugState.CurrentLineId;
            string runtimeKey = VNRuntimeDebugState.CurrentScriptName + "\0" + rtLineId;
            if (!string.IsNullOrEmpty(rtLineId) && runtimeKey != _followedRuntimeLineId)
            {
                _followedRuntimeLineId = runtimeKey;
                FollowRuntimeLine(rtLineId);
                _runtimeVisualsDirty = true;
            }

            // ② 节点/文本状态刷新（版本脏检查）
            if (VNRuntimeDebugState.Version != _lastDebugVersion)
            {
                _lastDebugVersion = VNRuntimeDebugState.Version;
                _runtimeVisualsDirty = true;
            }

            if (_runtimeVisualsDirty)
            {
                _runtimeVisualsDirty = false;
                var row = CurrentRow;
                ApplyRuntimeVisualStates(row != null
                    ? VNRuntimeDebugState.GetLineState(_scriptName, row.Id)
                    : null);
            }

            // ③ 只读锁定：Play 模式下禁用编辑/保存
            SyncRuntimeReadOnlyUi();
        }

        /// <summary>运行时行 ID 变化 → 编辑器翻页跟随（同剧本按 ID 定位，跨剧本切换 CSV）。</summary>
        private void FollowRuntimeLine(string lineId)
        {
            // 跨剧本跟随：运行时 loadscript 切了剧本
            if (!string.IsNullOrEmpty(VNRuntimeDebugState.CurrentScriptName) &&
                VNRuntimeDebugState.CurrentScriptName != _scriptName)
            {
                string csvPath = FindCsvPathByName(VNRuntimeDebugState.CurrentScriptName);
                if (string.IsNullOrEmpty(csvPath) || !TryLoadCsv(csvPath))
                {
                    ShowNotification(new GUIContent("未找到运行中的剧本，已暂停跟随"));
                    return;
                }
            }
            if (_rowIndex.TryGetValue(lineId, out int index)) SelectRow(index);
            else
            {
                _currentRowIndex = -1;
                RefreshAll();
            }
        }

        private static string FindCsvPathByName(string scriptName)
        {
            return VNScriptCsvLocator.FindCsvPath(scriptName);
        }

        /// <summary>
        /// 应用运行时节点状态与文本染色。state 为 null（该行未播放 / 退出 Play）时全部复位。
        /// </summary>
        private void ApplyRuntimeVisualStates(LineNodeState state)
        {
            _graphView.SetRuntimeNodeStates(state);
            var row = CurrentRow;
            if (state != null && row != null && RowPromotion.DetermineForm(row.Command) == RowForm.Custom)
            {
                SplitCommandColumn(row.Command, out string entry, out string confirm);
                _textChain?.SetRuntimeSourceTexts(entry, confirm);
            }
            else _textChain?.SetRuntimeSourceTexts("", "");
            _textChain?.SetRuntimeHighlights(state);
        }

        /// <summary>节点双击：Play 模式下从该节点重播（前置 Simulate + 从节点开始执行）。</summary>
        private void HandleNodeDoubleClicked(VNNodeViewBase view)
        {
            if (!EditorApplication.isPlaying) return;
            if (view?.Data == null) return;

            var row = CurrentRow;
            if (row == null || string.IsNullOrEmpty(_csvPath)) return;

            // 普通/增强行（无定制命令链）与哨兵节点：整行重播（隐式演出路径）
            if (RowPromotion.DetermineForm(row.Command) != RowForm.Custom ||
                view.Data.SourcePosition < 0)
            {
                ShowNotification(new GUIContent($"从行 {row.Id} 整行重播…"));
                VNAPI.StartGame(_scriptName, row.Id);
                return;
            }

            ShowNotification(new GUIContent($"从 {view.Data.CommandName} 重播…"));
            VNAPI.ReplayFromCommand(_scriptName, row.Id, view.Data.SourcePosition, view.IsConfirmChain);
        }

        /// <summary>进 Play 前自动保存未保存修改（与「运行」按钮一致，无弹窗）。</summary>
        private void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode) SavePositionsOnly(CurrentRow);
            if (change == PlayModeStateChange.ExitingEditMode && _isDirty)
            {
                // 【Fix-50】进 Play 前只落盘 CSV（快速原子写）；镜像写回 xlsx 推迟到退出 Play 后。
                // 原实现同步执行"读 xlsx → ClosedXML 写回 →（可能弹 Kill 确认）→ 重试 Sleep"，
                // 点 Play 后编辑器冻结数秒、状态切换路径上还可能弹窗打断。
                SaveCurrentRow(skipMirrorWriteBack: true);
                if (!_lastSaveSucceeded) EditorApplication.isPlaying = false;
            }
            else if (change == PlayModeStateChange.EnteredEditMode)
            {
                RetryMirrors();
                SetDraftLock(!_textChain.CanEditGraph);
                UpdateHeaderAndStatus();
            }
        }

        /// <summary>Play 模式下锁定编辑：按钮禁用 + 文本编辑器切到重播模式 + 行级状态徽章。</summary>
        private void SyncRuntimeReadOnlyUi()
        {
            bool locked = EditorApplication.isPlaying;
            RefreshHistory();
            _retryButton.SetEnabled(!locked);
            if (locked) _nextLineButton.style.display = DisplayStyle.None;
            _saveButton?.SetEnabled(!locked && CurrentRow != null && !_draftLocked);
            _resetButton?.SetEnabled(!locked);
            _paletteColumn?.SetEnabled(!locked);
            _inspectorColumn?.SetEnabled(!locked);
            _textChain?.SetRuntimeReplayMode(locked || CurrentRow == null);

            // 行级状态徽章（普通/增强行的"正在播放/已播放"标记）
            if (_runtimeBadge == null) return;
            if (!locked)
            {
                _runtimeBadge.text = "";
                return;
            }
            var row = CurrentRow;
            if (row == null)
            {
                _runtimeBadge.text = "";
                return;
            }
            var state = VNRuntimeDebugState.GetLineState(_scriptName, row.Id);
            if (state == null)
            {
                _runtimeBadge.text = "未播放";
                return;
            }
            _runtimeBadge.text = (_scriptName == VNRuntimeDebugState.CurrentScriptName && row.Id == VNRuntimeDebugState.CurrentLineId && state.Playing)
                ? "▶ 播放中"
                : "已播放";
        }

        /// <summary>文本编辑器双击命令 token：Play 模式下从该命令重播。</summary>
        private void HandleTextDoubleClicked(int startPosition, bool isConfirm)
        {
            if (!EditorApplication.isPlaying) return;
            var row = CurrentRow;
            if (row == null || string.IsNullOrEmpty(_csvPath)) return;

            // 普通/增强行：整行重播
            if (RowPromotion.DetermineForm(row.Command) != RowForm.Custom)
            {
                ShowNotification(new GUIContent($"从行 {row.Id} 整行重播…"));
                VNAPI.StartGame(_scriptName, row.Id);
                return;
            }

            ShowNotification(new GUIContent("从文本命令重播…"));
            VNAPI.ReplayFromCommand(_scriptName, row.Id, startPosition, isConfirm);
        }

        private static string FindStyleSheetPath()
        {
            var guids = AssetDatabase.FindAssets("RowPerfEditor t:StyleSheet");
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.EndsWith("RowPerfEditor.uss")) return path;
            }
            return "";
        }

        // ==================== 工具栏 ====================

        private void BuildToolbar(VisualElement root)
        {
            var bar = new VisualElement();
            bar.AddToClassList("vn-toolbar");

            var scriptButton = new Button(ShowScriptPicker) { text = "选择剧本" };
            scriptButton.tooltip = "选择要编辑的剧本 CSV";
            bar.Add(scriptButton);

            bar.Add(MakeDivider());

            var prev = new Button(() => StepRow(-1)) { text = "◀" };
            prev.tooltip = "上一行";
            bar.Add(prev);

            _lineIdField = new TextField { value = "" };
            _lineIdField.style.width = 74;
            _lineIdField.tooltip = "输入行 ID 后回车跳转";
            _lineIdField.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
                {
                    GotoLineId(_lineIdField.value);
                    evt.StopPropagation();
                }
            });
            bar.Add(_lineIdField);

            var next = new Button(() => StepRow(1)) { text = "▶" };
            next.tooltip = "下一行";
            bar.Add(next);
            bar.Add(new Button(ShowRowPicker) { text = "找行", tooltip = "筛选行号、说话人或台词" });

            bar.Add(MakeDivider());

            var undo = _undoButton = new Button(PerformUndo) { text = "撤销" };
            undo.tooltip = "撤销 (Ctrl+Z)";
            bar.Add(undo);

            var redo = _redoButton = new Button(PerformRedo) { text = "重做" };
            redo.tooltip = "重做 (Ctrl+Y)";
            bar.Add(redo);

            // 复制/粘贴按钮已移除：Ctrl+C / Ctrl+V 快捷键足够，工具栏留位置给更核心的动作。

            var relayout = new Button(() => _graphView?.RelayoutAll()) { text = "整理布局" };
            relayout.tooltip = "整理布局：按执行顺序重新排布全部节点";
            bar.Add(relayout);

            _lineSummary = new Label("");
            _lineSummary.AddToClassList("vn-line-summary");
            _lineSummary.style.flexGrow = 1;
            _lineSummary.style.flexShrink = 1;
            _lineSummary.RegisterCallback<MouseDownEvent>(evt => ShowRowPicker());

            // 视图控制：折叠/展开命令链文本侧边栏（靠左紧贴行摘要，与定制行徽章为"视图+行特性"组）
            _toggleTextChainButton = new Button(ToggleTextChainColumn) { text = "▶▶" };
            _toggleTextChainButton.tooltip = "折叠/展开命令链文本侧边栏";
            _toggleTextChainButton.AddToClassList("vn-toolbar-toggle");
            bar.Add(_toggleTextChainButton);
            _viewModeButton = new Button(() =>
            {
                EditorPrefs.SetInt(PrefsKeyViewMode, (EditorPrefs.GetInt(PrefsKeyViewMode, 0) + 1) % 3);
                ApplyViewMode();
            });
            _viewModeButton.tooltip = "切换：分屏 → 文本专注 → 节点专注";
            bar.Add(_viewModeButton);

            _formBadge = new Label("—");
            _formBadge.AddToClassList("vn-rowform-badge");
            bar.Add(_formBadge);

            _resetButton = new Button(ResetToTemplate) { text = "重置模板" };
            _resetButton.tooltip = "移除系统命令，恢复为数据列驱动的默认演出";
            _resetButton.AddToClassList("vn-rowform-reset");
            bar.Add(_resetButton);

            bar.Add(MakeDivider());

            // 【Fix-50】SaveCurrentRow 带可选参数后方法组不能直接转 Action，用 lambda 包裹
            _saveButton = new Button(() => SaveCurrentRow()) { text = "保存到 CSV" };
            _saveButton.AddToClassList("vn-save");
            _saveButton.tooltip = "保存命令和布局   Ctrl+S";
            bar.Add(_saveButton);

            // 主操作放最右：运行 = 触发引擎开始播放（最频繁的最终动作）
            var runButton = _runButton = new Button(RunCurrentRow) { text = "▶ 从本行试玩" };
            runButton.tooltip = "运行本行：进入 Play 模式，从当前行 ID 开始播放（未保存的修改会自动保存）";
            runButton.AddToClassList("vn-toolbar-run");
            bar.Add(runButton);

            root.Add(bar);
            var context = new VisualElement();
            context.AddToClassList("vn-story-context");
            context.Add(_lineSummary);
            _summaryButton = new Button(() =>
            {
                _expandedSummary = !_expandedSummary;
                _lineSummary.style.whiteSpace = _expandedSummary ? WhiteSpace.Normal : WhiteSpace.NoWrap;
                _summaryButton.text = _expandedSummary ? "收起台词" : "展开台词";
                UpdateHeaderAndStatus();
            }) { text = "展开台词" };
            context.Add(_summaryButton);
            context.Add(_reloadButton = new Button(ReloadScript) { text = "重新加载", tooltip="重新读取 CSV，保留当前行 ID" });
            context.Add(_reviewButton = new Button(() => ScriptFiles.Review(_csvPath)){text="核对 Excel"});
            root.Add(context);
        }

        private static VisualElement MakeDivider()
        {
            var d = new VisualElement();
            d.AddToClassList("vn-toolbar-divider");
            return d;
        }

        private void BuildStatusBar(VisualElement root)
        {
            var bar = new VisualElement();
            bar.AddToClassList("vn-statusbar");

            // R10：运行时行级状态徽章（▶ 播放中 / 已播放 / 未播放；非 Play 隐藏）
            _runtimeBadge = new Label("");
            _runtimeBadge.AddToClassList("vn-runtime-badge");
            bar.Add(_runtimeBadge);

            _statusForm = new Label("");
            bar.Add(_statusForm);

            _statusValidation = new Label("");
            _statusValidation.AddToClassList("vn-validation");
            _statusValidation.RegisterCallback<MouseDownEvent>(_ => ShowIssues());
            bar.Add(_statusValidation);
            _nextLineButton = new Button(() => _textChain.AppendNextLine())
                { text = "补上下一行", tooltip = "在确认段末尾串行添加 nextline()，可撤销" };
            _nextLineButton.style.display = DisplayStyle.None;
            bar.Add(_nextLineButton);
            _recoveryButton = new Button(() =>
            {
                EditorGUIUtility.systemCopyBuffer = _recoveryText;
                ShowNotification(new GUIContent("已复制重载前的草稿"));
            }) { text = "复制草稿" };
            _recoveryButton.style.display = string.IsNullOrEmpty(_recoveryText) ? DisplayStyle.None : DisplayStyle.Flex;
            bar.Add(_recoveryButton);
            _retryButton = new Button(RetryMirrors) { tooltip = "重试未完成的 Excel 回写，出现冲突时保留 CSV" };
            bar.Add(_retryButton);
            ShowMirrorStatus();

            _statusUndo = new Label("");
            bar.Add(_statusUndo);

            _statusChain = new Label("");
            _statusChain.style.flexGrow = 1;
            _statusChain.style.overflow = Overflow.Hidden;
            _statusChain.RegisterCallback<MouseDownEvent>(evt =>
            {
                if (!_textChain.Flush() || !TryBuildCommand(out string value, out _)) return;
                EditorGUIUtility.systemCopyBuffer = value;
                ShowNotification(new GUIContent("已复制将写入 CSV 的 Command"));
            });
            bar.Add(_statusChain);

            root.Add(bar);
        }

        // ==================== CSV 载入 ====================

        private void ShowRowPicker()
        {
            if (_rows.Count == 0) return;
            UnityEditor.PopupWindow.Show(_lineSummary.worldBound, new RowPicker(this));
        }

        private sealed class RowPicker : PopupWindowContent
        {
            private readonly RowPerfEditorWindow _owner;
            private readonly List<int> _matches = new List<int>();
            private string _query;
            private Vector2 _scroll;
            private int _selected;
            public RowPicker(RowPerfEditorWindow owner) { _owner = owner; }
            public override Vector2 GetWindowSize() => new Vector2(470, 336);

            public override void OnGUI(Rect rect)
            {
                GUI.SetNextControlName("RowFilter");
                string query = EditorGUI.TextField(new Rect(8, 8, rect.width - 16, 22),
                    _query ?? "", EditorStyles.toolbarSearchField);
                if (_query == null) EditorGUI.FocusTextInControl("RowFilter");
                if (query != _query)
                {
                    _query = query;
                    _matches.Clear();
                    _selected = 0;
                    _scroll = Vector2.zero;
                    for (int i = 0; i < _owner._rows.Count; i++)
                    {
                        var row = _owner._rows[i];
                        if (row.Id.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            row.Speaker.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            row.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                            _matches.Add(i);
                    }
                }
                var e = Event.current;
                if (e.type == EventType.KeyDown && _matches.Count > 0)
                {
                    if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
                    {
                        e.Use();
                        Choose(_selected);
                        return;
                    }
                    if (e.keyCode == KeyCode.UpArrow || e.keyCode == KeyCode.DownArrow)
                    {
                        _selected = Mathf.Clamp(_selected + (e.keyCode == KeyCode.UpArrow ? -1 : 1), 0, _matches.Count - 1);
                        _scroll.y = Mathf.Clamp(_scroll.y, _selected * 25 - 245, _selected * 25);
                        e.Use();
                    }
                }
                GUI.Label(new Rect(8, 30, rect.width - 16, 20), $"按行号、说话人或台词筛选    {_matches.Count} 行", EditorStyles.miniLabel);
                _scroll = GUI.BeginScrollView(new Rect(4, 52, rect.width - 8, rect.height - 56), _scroll,
                    new Rect(0, 0, rect.width - 26, _matches.Count * 25));
                int first = Mathf.Max(0, (int)(_scroll.y / 25));
                int clicked = -1;
                for (int i = first; i < Mathf.Min(first + 13, _matches.Count); i++)
                {
                    var row = _owner._rows[_matches[i]];
                    Rect bounds = new Rect(0, i * 25, rect.width - 26, 24);
                    if (i == _selected) EditorGUI.DrawRect(bounds, new Color(.18f, .4f, .64f, .55f));
                    if (GUI.Button(bounds, $"{row.Id}    {row.Speaker}    {row.Text.Replace('\n', ' ')}", EditorStyles.label))
                        clicked = i;
                }
                GUI.EndScrollView();
                if (clicked >= 0) Choose(clicked);
            }

            private void Choose(int i)
            {
                int index = _matches[i];
                editorWindow.Close();
                if (_owner != null && index != _owner._currentRowIndex && _owner.ConfirmDiscardIfDirty())
                    _owner.SelectRow(index);
            }
        }

        private void ShowScriptPicker()
        {
            var paths = FindScriptCsvPaths();
            if (paths.Count == 0)
            {
                EditorUtility.DisplayDialog("没有找到剧本",
                    "工程中未找到剧本 CSV。请先用「剧本管理器」新建剧本并执行转换。", "好");
                return;
            }

            var menu = new GenericMenu();
            foreach (string path in paths)
            {
                string display = Path.GetFileNameWithoutExtension(path);
                string captured = path;
                menu.AddItem(new GUIContent(display), path == _csvPath, () =>
                {
                    if (TryLoadCsv(captured) && _rows.Count > 0) SelectRow(0);
                });
            }
            menu.ShowAsContext();
        }

        /// <summary>【Fix-ScriptPicker】统一走 VNScriptCsvLocator：剧本输出目录顶层 CSV，
        /// 翻译表（语言文件夹/自建表）不再混入「选择剧本」下拉。</summary>
        private static List<string> FindScriptCsvPaths()
        {
            return VNScriptCsvLocator.GetAllCsvPaths();
        }

        private void TryAutoSelectScript()
        {
            var paths = FindScriptCsvPaths();
            if (paths.Count == 0)
            {
                _lineSummary.text = "未找到剧本 CSV —— 请先用「剧本管理器」新建并转换剧本";
                return;
            }

            LoadCsv(paths[0]);
            if (_rows.Count > 0) SelectRow(0);
        }

        /// <summary>载入 CSV。解析复用与运行时相同的列约定，避免两处格式理解不一致。</summary>
        public void LoadCsv(string csvPath) => TryLoadCsv(csvPath);

        private bool TryLoadCsv(string csvPath)
        {
            RowScriptDocument document;
            try { document = new RowScriptDocument(csvPath); }
            catch (Exception e)
            {
                ShowNotification(new GUIContent("打开失败 · " + e.Message));
                if (CurrentRow == null) _lineSummary.text = e.Message;
                return false;
            }
            if (!EditorApplication.isPlaying && _rows.Count > 0 && _isDirty)
            {
                if (!ConfirmDiscardIfDirty()) return false;
                // Saving the current script in the dialog can invalidate the previously read snapshot.
                if (string.Equals(csvPath, _csvPath, StringComparison.OrdinalIgnoreCase))
                {
                    try { document = new RowScriptDocument(csvPath); }
                    catch (Exception e) { ShowNotification(new GUIContent(e.Message)); return false; }
                }
            }
            SavePositionsOnly(CurrentRow);
            _textChain?.CancelPending();
            _csvPath = csvPath;
            _header = document.Header;
            _scriptName = Path.GetFileNameWithoutExtension(csvPath);
            _rows.Clear();
            _rowIndex.Clear();
            ResetRowContext();
            foreach (var cells in document.Rows)
            {
                var row = document.CommandIndex == 12 ? ReadWideRow(cells) : ReadLegacyRow(cells);
                row.Id = row.Id.Trim();
                if (row.Id.Length > 0) _rowIndex.Add(row.Id, _rows.Count);
                _rows.Add(row);
            }
            _inspector.LineIds = _rowIndex.Keys.ToList();
            if (_rows.Count == 0) RefreshAll();
            return true;
        }

        /// <summary>读 14 列格式（与 ScriptParser 的列序严格一致）。</summary>
        private static CsvRow ReadWideRow(string[] c)
        {
            return new CsvRow
            {
                Id = c[0],
                Speaker = c[1],
                HeadProfile = c[2],
                CharLeft = c[3],
                CharMidLeft = c[4],
                CharMid = c[5],
                CharMidRight = c[6],
                CharRight = c[7],
                Text = c[8],
                Background = c[9],
                Bgm = c[10],
                Voice = c[11],
                Command = c[12],

            };
        }

        /// <summary>读旧 12 列格式（无 CharML / CharMR 两列）。</summary>
        private static CsvRow ReadLegacyRow(string[] c)
        {
            return new CsvRow
            {
                Id = c[0],
                Speaker = c[1],
                HeadProfile = c[2],
                CharLeft = c[3],
                CharMidLeft = "",
                CharMid = c[4],
                CharMidRight = "",
                CharRight = c[5],
                Text = c[6],
                Background = c[7],
                Bgm = c[8],
                Voice = c[9],
                Command = c[10],

            };
        }


        // ==================== 行切换 ====================

        private void StepRow(int delta)
        {
            if (_rows.Count == 0) return;
            int target = Mathf.Clamp(_currentRowIndex + delta, 0, _rows.Count - 1);
            if (target == _currentRowIndex) return;
            if (!ConfirmDiscardIfDirty()) return;

            _textChain?.CancelPending();

            if (target != _currentRowIndex) SelectRow(target);
        }

        public void GotoLineId(string lineId)
        {
            if (string.IsNullOrWhiteSpace(lineId) || _rows.Count == 0) return;
            if (!_rowIndex.TryGetValue(lineId.Trim(), out int index))
            {
                EditorUtility.DisplayDialog("未找到行", $"剧本中不存在行 ID：{lineId}", "好");
                return;
            }
            if (index == _currentRowIndex) return;
            if (!ConfirmDiscardIfDirty()) return;
            _textChain?.CancelPending();
            SelectRow(index);
        }

        private void SelectRow(int index)
        {
            if (index < 0 || index >= _rows.Count) return;

            SavePositionsOnly(CurrentRow);
            _textChain.CancelPending();
            _currentRowIndex = index;
            _isDirty = false;
            _textParseError = null;
            _savedCommand = CurrentRow.Command;
            _undoStack.Clear(); // 撤销不跨行

            RefreshAll();
            PushUndoSnapshot("打开行");
            UpdateHeaderAndStatus();

            // R10：切行后刷新该行的运行时历史状态（会话内按行持久）
            _runtimeVisualsDirty = true;
        }

        // ==================== 图重建与刷新 ====================

        private void RefreshAll()
        {
            if (_graphView == null) return;

            var row = CurrentRow;
            if (row == null)
            {
                _graphView.Rebuild(new ChainGraph(), new ChainGraph());
                _inspector?.Show(null);
                _textChain.SetTexts("", "", true);
                _textChain.SetRuntimeReplayMode(true);
                SetDraftLock(true);
                UpdateHeaderAndStatus();
                return;
            }

            _lineIdField.SetValueWithoutNotify(row.Id);

            SplitCommandColumn(row.Command, out string entryText, out string confirmText);

            // 2026-09-04：所有行都有默认出口段——Command 列未声明 @Confirm: 时，
            // 视图合成 nextline() 出口段（文本编辑器显示 @Confirm: nextline()，
            // 图中出口泳道含 nextline 节点）。保存时兜底写回，见 SaveCurrentRow。
            if (string.IsNullOrWhiteSpace(confirmText)) confirmText = "nextline()";

            var form = RowPromotion.DetermineForm(row.Command);

            // 2026-08-28：模板按 Char 列实际填写过滤——只生成用户用到的立绘槽位节点，
            // 避免编辑器视图里堆满 5 个空槽位（用户在 Excel 改了 Char 列后，
            // 切回该行 / 重新打开编辑器即生效）。
            var filledSlots = CollectFilledSlots(row);

            // 2026-08-27（用户 Q1）：默认演出彻底展开，删除折叠胶囊。
            // Normal 行 → 合成纯系统命令模板图；
            // Enhanced 行 → 合成"系统命令 -> 用户链"完整模板图；
            // Custom 行 → 原样渲染。
            // 用户一旦编辑合成图（HandleGraphChanged 置 dirty），保存即"提升"写入 Command 列。
            ChainGraph entryGraph;
            switch (form)
            {
                case RowForm.Normal:
                    entryGraph = BuildGraph(DefaultPerformanceTemplate.BuildText(null, filledSlots), isConfirm: false);
                    _syntheticTemplate = true;
                    break;
                case RowForm.Enhanced:
                    entryGraph = BuildGraph(DefaultPerformanceTemplate.BuildText(entryText, filledSlots), isConfirm: false);
                    _syntheticTemplate = true;
                    break;
                default:
                    entryGraph = BuildGraph(entryText, isConfirm: false);
                    _syntheticTemplate = false;
                    break;
            }

            var confirmGraph = BuildGraph(confirmText, isConfirm: true);

            _graphView.LineContext = BuildLineContext(row);
            _graphView.Rebuild(entryGraph, confirmGraph,
                GraphPosStore.LoadPositions(_csvPath, row.Id),
                templateCollapsed: false, showTemplate: false, frameAll: true);

            // 同步链文本到中部文本编辑器（合成模板时显示完整模板文本）
            // 2026-09-01 v3：CSV 紧凑形式 → 格式化形式（含换行 + 4 空格缩进）显示。
            // 2026-09-03 修复：合成模板行同样过 FormatTextForEditor —— 旧代码直接输出
            // BuildText 的紧凑单行文本，Normal/Enhanced 行失去"规则排序"（只有 Custom 行正常）。
            string entryDisplay = _syntheticTemplate
                ? FormatTextForEditor(DefaultPerformanceTemplate.BuildText(
                    form == RowForm.Enhanced ? entryText : null, filledSlots))
                : FormatTextForEditor(entryText);
            _textChain.SetRuntimeReplayMode(EditorApplication.isPlaying);
            _textChain.SetTexts(entryDisplay, FormatTextForEditor(confirmText), force: true);
            _textParseError = null;
            _entryDisplay = _textChain.GetEntryText();
            _confirmDisplay = _textChain.GetConfirmText();
            var source = new RowCommandText(row.Command);
            if (!source.TryParse(out _, out _, out int errorAt, out string message))
            {
                _textChain.SetTexts(row.Command, "", true);
                _textParseError = message;
                _textChain.SetError(message, errorAt);
            }
            SetDraftLock(_textParseError != null);
            IndexCommands();

            Validate();
            UpdateHeaderAndStatus();
        }

        /// <summary>
        /// 命令链文本 → 图（含哨兵装配与锚点边铺设）。
        /// 2026-08-28：终端哨兵常驻图数据——终端视图、锚点边全部由数据驱动渲染。
        /// </summary>
        private static ChainGraph BuildGraph(string chainText, bool isConfirm)
        {
            if (string.IsNullOrWhiteSpace(chainText))
                return BuildGraph((ChainNode)null, isConfirm);

            var parsed = ChainParser.Parse(chainText);
            return BuildGraph(parsed.Root, isConfirm);
        }

        /// <summary>
        /// 已知 ChainNode 根 → 图（解析失败时 Root 为 null → 返回只含哨兵节点的图）。
        /// </summary>
        private static ChainGraph BuildGraph(ChainNode root, bool isConfirm)
        {
            var graph = new ChainGraph();
            if (root != null) graph = AstToGraph.Convert(root);

            // 解析产物是合法 SP 图：装配哨兵并铺设锚点边（Start→链头、链尾→End）
            ChainGraphDumper.EnsureSentinels(graph, isConfirm, linkAnchors: true);
            return graph;
        }

        /// <summary>
        /// 收集该行 Char 列里**实际填了角色**的槽位代码（2026-08-28）。
        ///
        /// <para>
        /// 模板按此集合过滤 <c>showChar</c> 节点——只生成用户真正用到的立绘槽位，
        /// 避免编辑器视图里堆满 5 个空槽位节点（用户体验噪音）。
        /// </para>
        ///
        /// <para>
        /// 维护原视觉顺序（L → ML → M → MR → R），与 Excel 槽位列顺序一致——
        /// 生成出的 <c>showChar</c> 在图编辑器里也是左→右排布。
        /// </para>
        /// </summary>
        private static List<string> CollectFilledSlots(CsvRow row)
        {
            if (row == null) return new List<string>();

            var filled = new List<string>(5);
            if (!string.IsNullOrWhiteSpace(row.CharLeft))     filled.Add("L");
            if (!string.IsNullOrWhiteSpace(row.CharMidLeft))  filled.Add("ML");
            if (!string.IsNullOrWhiteSpace(row.CharMid))      filled.Add("M");
            if (!string.IsNullOrWhiteSpace(row.CharMidRight)) filled.Add("MR");
            if (!string.IsNullOrWhiteSpace(row.CharRight))    filled.Add("R");
            return filled;
        }

        /// <summary>把 Command 列拆为进入段与出口段（与 ScriptParser 同规则，引号感知）。</summary>
        private static void SplitCommandColumn(string command, out string entry, out string confirm)
        {
            var parts = new RowCommandText(command);
            entry = parts.Entry.Trim();
            confirm = parts.Confirm.Trim();
        }

        public static int IndexOfConfirmToken(string source) => ScriptParser.IndexOfConfirmToken(source);

        private VNLineContext BuildLineContext(CsvRow row)
        {
            return new VNLineContext(
                lineID: row.Id,
                lineIndex: _currentRowIndex,
                speaker: row.Speaker,
                text: row.Text,
                headProfile: row.HeadProfile,
                background: row.Background,
                bgm: row.Bgm,
                voice: row.Voice,
                charLeft: row.CharLeft,
                charMidLeft: row.CharMidLeft,
                charMid: row.CharMid,
                charMidRight: row.CharMidRight,
                charRight: row.CharRight,
                isSimulating: false);
        }

        private CsvRow CurrentRow =>
            _currentRowIndex >= 0 && _currentRowIndex < _rows.Count ? _rows[_currentRowIndex] : null;

        private void UpdateHeaderAndStatus()
        {
            hasUnsavedChanges = _isDirty;
            var row = CurrentRow;

            _reviewButton.SetEnabled(!EditorApplication.isPlaying && !string.IsNullOrEmpty(_csvPath) && !_isDirty);
            _summaryButton.SetEnabled(row != null);
            _reloadButton.SetEnabled(!EditorApplication.isPlaying);
            _runButton.SetEnabled(!string.IsNullOrEmpty(row?.Id) && _textParseError == null);
            if (row == null)
            {
                _lineIdField.SetValueWithoutNotify("");
                RefreshHistory();
                _lineSummary.text = string.IsNullOrEmpty(_csvPath)
                    ? "未选择剧本"
                    : $"{_scriptName} — 无可编辑行";
                _formBadge.text = "—";
                _statusForm.text = "";
                _statusChain.text = "";
                _saveButton.SetEnabled(false);
                _resetButton.SetEnabled(false);
                _nextLineButton.style.display = DisplayStyle.None;
                _statusValidation.text = "";
                return;
            }

            string speaker = string.IsNullOrEmpty(row.Speaker) ? "（旁白）" : row.Speaker;
            string text = row.Text ?? "";
            if (!_expandedSummary && text.Length > 64) text = text.Substring(0, 64) + "…";

            bool valid = TryBuildCommand(out string value, out string reason);
            if (valid && _graphView.UnassignedCount == 0 && _entryValidation?.HasFatal != true &&
                _confirmValidation?.HasFatal != true && !_textChain.Pending)
                _isDirty = hasUnsavedChanges = value != _savedCommand;
            _reviewButton.SetEnabled(!EditorApplication.isPlaying && !_isDirty);
            string sync = _mirrors.Exists(m => m.Path == _csvPath && m.Id == row.Id) ? " · Excel 待同步" : "";
            _lineSummary.text = $"{_scriptName} · {row.Id}　{speaker}：「{text}」" +
                                (_isDirty ? "　●未保存" : sync);

            _lineSummary.tooltip = "点击按行号、说话人或台词筛选\n" + row.Text;
            var form = RowPromotion.DetermineForm(valid ? value : row.Command);
            _formBadge.text = RowPromotion.FormLabel(form);
            _formBadge.tooltip = RowPromotion.FormTooltip(form);
            foreach (RowForm kind in Enum.GetValues(typeof(RowForm)))
                _formBadge.EnableInClassList(RowPromotion.FormStyleClass(kind), form == kind);
            bool canEdit = !EditorApplication.isPlaying && !_draftLocked;
            _resetButton.SetEnabled(canEdit && form == RowForm.Custom && _graphView.UnassignedCount == 0);
            _statusForm.text = _syntheticTemplate && form != RowForm.Custom ? "默认演出" : "";
            RefreshHistory();
            _statusChain.text = !valid ? reason : string.IsNullOrEmpty(value) ? "CSV · 空命令" : "CSV · " + value.Replace("\n", " ");
            _statusChain.tooltip = valid ? "点击复制 Command 列\n" + value : reason;
            UpdateValidationStatus();
        }

        private void RefreshHistory()
        {
            bool text = _draftLocked && CurrentRow != null;
            bool enabled = !EditorApplication.isPlaying && CurrentRow != null;
            _undoButton.text = text ? "撤销输入" : "撤销图文";
            _redoButton.text = text ? "重做输入" : "重做图文";
            _undoButton.tooltip = text ? "撤销刚输入的文本" : "恢复上一版节点和命令。文本区 Ctrl+Z 只撤销输入。";
            _redoButton.tooltip = text ? "恢复刚撤销的输入" : "恢复撤销前的图文版本";
            _undoButton.SetEnabled(enabled && (text ? _textChain.CanUndo : _undoStack.CanUndo));
            _redoButton.SetEnabled(enabled && (text ? _textChain.CanRedo : _undoStack.CanRedo));
            _statusUndo.text = !text && _undoStack.CanUndo ? $"可撤销 {_undoStack.Depth - 1}" : "";
        }

        private void ShowIssues()
        {
            if (!_textChain.Flush() || _textParseError != null)
            {
                EditorPrefs.SetBool(PrefsKeyTextChainCollapsed, false);
                if (EditorPrefs.GetInt(PrefsKeyViewMode, 0) == 2) EditorPrefs.SetInt(PrefsKeyViewMode, 0);
                ApplyViewMode();
                _textChain.RevealError();
                return;
            }
            var menu = new GenericMenu();
            int count = 0;
            void Add(string label, bool confirm, string id, bool loose = false)
            {
                var content = new GUIContent($"{++count} · {label.Replace('/', '／')}");
                if (id == null) menu.AddDisabledItem(content);
                else menu.AddItem(content, false, () =>
                {
                    if (EditorPrefs.GetInt(PrefsKeyViewMode, 0) == 1)
                    {
                        EditorPrefs.SetInt(PrefsKeyViewMode, 0);
                        ApplyViewMode();
                    }
                    _graphView.FocusNode(confirm, id, true, loose);
                });
            }
            foreach (var node in _graphView.UnassignedGraph.Nodes)
                Add("待连接 · " + node.CommandName, false, node.Id, true);
            foreach (var result in new[] { _entryValidation, _confirmValidation })
            {
                if (result == null) continue;
                bool confirm = result == _confirmValidation;
                foreach (var issue in result.Issues)
                    Add((confirm ? "确认后 · " : "进入时 · ") + issue.Message, confirm, issue.NodeIds?.FirstOrDefault());
            }
            if (count != 0) menu.ShowAsContext();
        }

        private static string SerializeGraphSafe(ChainGraph graph)
        {
            // 2026-08-28：哨兵常驻后 NodeCount 恒 > 0——空链判定改用 HasContent
            if (graph == null || !ChainGraphDumper.HasContent(graph)) return "";
            var converted = GraphToAst.Convert(graph);
            return converted.Success
                ? ChainSerializer.Serialize(converted.Root)
                : "(图结构待修正)";
        }

        // ==================== 校验 ====================

        private void Validate()
        {
            if (_graphView == null) return;

            bool entryHasChoice = GraphContainsCommand(_graphView.EntryGraph, "choice");

            _entryValidation = ChainGraphValidator.Validate(
                _graphView.EntryGraph, isConfirmSection: false);
            _confirmValidation = ChainGraphValidator.Validate(
                _graphView.ConfirmGraph, isConfirmSection: true,
                entrySectionHasChoice: entryHasChoice);

            _graphView.ApplyValidation(_entryValidation, _confirmValidation);
            UpdateValidationStatus();
        }

        private static bool GraphContainsCommand(ChainGraph graph, string commandName)
        {
            if (graph == null) return false;
            foreach (var node in graph.Nodes)
                if ((node.Kind == ChainGraphNodeKind.Choice && commandName == "choice") ||
                    node.Kind == ChainGraphNodeKind.Command &&
                    string.Equals(node.CommandName, commandName, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private void UpdateValidationStatus()
        {
            if (_statusValidation == null) return;
            _statusValidation.tooltip = _textParseError ?? "点击查看问题并定位节点";
            bool canSave = !EditorApplication.isPlaying && !_draftLocked && !string.IsNullOrWhiteSpace(CurrentRow?.Id);
            int fatal = (_entryValidation?.FatalCount ?? 0) + (_confirmValidation?.FatalCount ?? 0);
            int unassigned = _graphView?.UnassignedCount ?? 0;
            int warn = (_entryValidation?.WarningCount ?? 0) + (_confirmValidation?.WarningCount ?? 0);

            _nextLineButton.style.display = canSave && fatal == 0 && unassigned == 0 &&
                _confirmValidation?.Issues.Any(x => x.RuleId == 12) == true &&
                !_confirmValidation.Issues.Any(x => x.RuleId == 11) &&
                !_graphView.ConfirmGraph.Nodes.Any(n => ChainParser.IsFlowCommand(n.CommandName))
                ? DisplayStyle.Flex : DisplayStyle.None;

            if (!string.IsNullOrEmpty(_textParseError))
            {
                _statusValidation.text = _textParseError;
                _statusValidation.style.color = new Color(0.78f, 0.35f, 0.31f);
                _saveButton?.SetEnabled(false);
                return;
            }

            if (unassigned > 0)
            {
                _statusValidation.text = $"[X] {unassigned} 个命令块待连接（无法保存）";
                _statusValidation.style.color = new Color(0.78f, 0.35f, 0.31f);
            }
            else if (fatal > 0)
            {
                _statusValidation.text = $"[X] {fatal} 个致命错误（无法保存）" +
                                         (warn > 0 ? $" · {warn} 警告" : "");
                _statusValidation.style.color = new Color(0.78f, 0.35f, 0.31f);
            }
            else if (warn > 0)
            {
                _statusValidation.text = $"[!] {warn} 个警告（可保存）";
                _statusValidation.style.color = new Color(0.78f, 0.63f, 0.24f);
            }
            else
            {
                _statusValidation.text = "[OK] 校验通过";
                _statusValidation.style.color = new Color(0.50f, 0.67f, 0.36f);
            }

            _saveButton?.SetEnabled(canSave && fatal == 0 && unassigned == 0);
        }

        // ==================== 交互处理 ====================

        private void HandleCreateNode(string commandName, bool isConfirm, Vector2? position)
        {
            if (EditorApplication.isPlaying) return; // R10：运行时锁定编辑
            if (CurrentRow == null) return;

            // 有拖拽落点用落点，否则在泳道起始位置创建。
            // 起始位置 = layer 1 的 X（与 Sugiyama 分层布局对齐）；
            // 多次连续拖入时 X 随机微偏移，避免完全重叠。
            Vector2 pos = position ?? new Vector2(
                ChainAutoLayout.StartX + ChainAutoLayout.NodeWidth + ChainAutoLayout.HorizontalGap
                    + UnityEngine.Random.Range(0, 3) * 30f,
                isConfirm ? ChainAutoLayout.ConfirmLaneY : ChainAutoLayout.EntryLaneY);

            var info = CommandMetaReader.Get(commandName);

            string defaultArgs = BuildDefaultArgs(info);
            var view = _graphView.CreateUnassignedNode(commandName, defaultArgs, pos);
            _graphView.ClearSelection();
            _graphView.AddToSelection(view);
        }

        /// <summary>
        /// 用元数据的默认值预填参数——比留空更友好：
        /// 用户看到的是可运行的命令，而非需要逐项猜测的空壳。
        /// 支持隐式绑定的参数保持为空（那是"引用数据列"的语义）。
        /// </summary>
        private static string BuildDefaultArgs(VNCommandInfo info)
        {
            if (info == null || !info.HasMeta || info.Parameters.Count == 0) return "";

            // 条件命令族（jumpif / loadscriptif 等）：flag + condition 共享序列化段 0，
            // 不为其生成独立段——默认 args 段数 = 元数据参数数 - 1。
            bool condFamily = info.Parameters.Count >= 2
                && info.Parameters[0].Type == VNParamType.FlagName
                && info.Parameters[1].Type == VNParamType.FlagCondition;

            var values = new List<string>();
            foreach (var p in info.Parameters)
            {
                if (condFamily && p.Type == VNParamType.FlagCondition) continue;
                if (p.ImplicitBinding) { values.Add(""); continue; }
                values.Add(p.Default ?? "");
            }

            while (values.Count > 0 && string.IsNullOrEmpty(values[values.Count - 1]))
                values.RemoveAt(values.Count - 1);

            return string.Join(info.ArgSeparator.ToString(), values);
        }

        private void HandleCreateForkJoin(bool isConfirm)
        {
            if (EditorApplication.isPlaying) return; // R10：运行时锁定编辑
            if (CurrentRow == null) return;

            // Fork/Join 落在 layer 1 上（与命令节点初始落点同列）——用户拖动后自由安排。
            Vector2 pos = new Vector2(
                ChainAutoLayout.StartX + ChainAutoLayout.NodeWidth + ChainAutoLayout.HorizontalGap,
                isConfirm ? ChainAutoLayout.ConfirmLaneY : ChainAutoLayout.EntryLaneY);

            _graphView.CreateForkJoinPair(pos, isConfirm);
        }

        // ---------------- R11：choice 选项面板交互 ----------------

        private void HandleAddChoiceOption()
        {
            if (EditorApplication.isPlaying) return;
            if (_selectedChoiceView == null) return;
            _graphView.AddChoiceOption(_selectedChoiceView);
            _inspector.Refresh();
        }

        private void HandleRemoveChoiceOption(int index)
        {
            if (EditorApplication.isPlaying) return;
            if (_selectedChoiceView == null) return;

            string optionText = _selectedChoiceView.Data?.ChoiceTexts != null &&
                                index < _selectedChoiceView.Data.ChoiceTexts.Count
                ? _selectedChoiceView.Data.ChoiceTexts[index] : "";
            string display = string.IsNullOrWhiteSpace(optionText) ? $"(选项 {index + 1})" : optionText;

            bool ok = EditorUtility.DisplayDialog(
                "删除选项？",
                $"将删除选项「{display}」，并级联删除其出端口连出的整条命令链。\n\n" +
                "此操作不可恢复，确定删除吗？",
                "删除", "取消");
            if (!ok) return;

            _graphView.RemoveChoiceOption(_selectedChoiceView, index);
            _inspector.Refresh();
        }

        /// <summary>选项链只读预览：从图实时序列化该选项端口的链文本。</summary>
        private string GetChoiceChainPreview(int portIndex)
        {
            if (_selectedChoiceView == null || _selectedChoiceView.Data == null) return "";
            var graph = _selectedChoiceView.IsUnassigned ? _graphView.UnassignedGraph :
                _selectedChoiceView.IsConfirmChain ? _graphView.ConfirmGraph : _graphView.EntryGraph;
            return GraphToAst.SerializeChoiceOptionChain(graph,
                _selectedChoiceView.Data.Id, portIndex);
        }

        private void SetDraftLock(bool locked)
        {
            _draftLocked = locked;
            RefreshHistory();
            _reviewButton.SetEnabled(!_isDirty && !EditorApplication.isPlaying && !string.IsNullOrEmpty(_csvPath));
            _runButton.SetEnabled(CurrentRow != null && _textParseError == null);
            _graphView.SetEnabled(!locked);
            bool canEdit = !locked && !EditorApplication.isPlaying;
            _paletteColumn.SetEnabled(canEdit);
            _inspectorColumn.SetEnabled(canEdit);
            if (locked)
            {
                _resetButton.SetEnabled(false);
                _nextLineButton.style.display = DisplayStyle.None;
            }
        }

        private void HandleGraphChanged()
        {
            if (_isRestoring || EditorApplication.isPlaying || _draftLocked) return;
            _isDirty = hasUnsavedChanges = true;
            var entry = SerializeForTextTab(_graphView.EntryGraph);
            var confirm = SerializeForTextTab(_graphView.ConfirmGraph);
            // Never erase a draft when a disconnected graph is temporarily unserializable.
            if (entry != null && NormalizeChain(entry) == NormalizeChain(_entryDisplay)) entry = _entryDisplay;
            if (confirm != null && NormalizeChain(confirm) == NormalizeChain(_confirmDisplay)) confirm = _confirmDisplay;
            if (entry != null && confirm != null &&
                (entry != _entryDisplay || confirm != _confirmDisplay))
            {
                _textChain.SetTexts(entry, confirm);
                _entryDisplay = _textChain.GetEntryText();
                _confirmDisplay = _textChain.GetConfirmText();
                IndexCommands();
            }
            Validate();
            PushUndoSnapshot("编辑");
            UpdateHeaderAndStatus();
        }

        private bool CommitText(RowCommandText parts)
        {
            if (_graphView == null || CurrentRow == null) return false;
            if (!parts.TryParse(out var entry, out var confirm, out int pos, out string message))
            {
                _textParseError = message;
                _textChain.SetError(message, pos);
                SetDraftLock(true);
                UpdateValidationStatus();
                return false;
            }
            bool entryChanged = parts.Entry != _entryDisplay;
            bool confirmChanged = parts.Confirm != _confirmDisplay;
            _textParseError = null;
            if (entryChanged || confirmChanged)
            {
                var a = entryChanged ? BuildGraph(entry.Root, false) : _graphView.EntryGraph;
                var b = confirmChanged ? BuildGraph(confirm.Root, true) : _graphView.ConfirmGraph;
                _graphView.Rebuild(a, b, _graphView.CollectPositions(), frameAll: false,
                    unassignedGraph: _graphView.UnassignedGraph);
                _entryDisplay = parts.Entry;
                _confirmDisplay = parts.Confirm;
                IndexCommands();
            }
            SetDraftLock(false);
            Validate();
            PushUndoSnapshot("编辑文本");
            UpdateHeaderAndStatus();
            return true;
        }

        // Match by path through the graph, not by command signature. Inserted nodes and
        // restored snapshots can have IDs unrelated to the new parser's ordinals.
        private void IndexCommands()
        {
            _offsets.Clear();
            void Map(ChainGraph graph, string text, bool confirm)
            {
                var displayed = BuildGraph(text, confirm);
                var edges = graph.Edges.ToLookup(e => e.FromId);
                var sourceEdges = displayed.Edges.ToLookup(e => e.FromId);
                var pending = new Stack<(string id, string source)>();
                var seen = new HashSet<string>();
                string start = ChainGraphDumper.SentinelId(confirm, true);
                pending.Push((start, start));
                while (pending.Count > 0)
                {
                    var pair = pending.Pop();
                    if (!seen.Add(pair.id)) continue;
                    var node = graph.GetNode(pair.id);
                    var match = displayed.GetNode(pair.source);
                    if (node == null || match == null || node.Kind != match.Kind) continue;
                    if (match.SourcePosition >= 0) _offsets[node] = match.SourcePosition;
                    var next = edges[pair.id].OrderBy(e => e.PortIndex).ToArray();
                    var targets = sourceEdges[pair.source].OrderBy(e => e.PortIndex).ToArray();
                    if (next.Length != targets.Length) continue;
                    for (int i = 0; i < next.Length; i++)
                        if (next[i].PortIndex == targets[i].PortIndex)
                            pending.Push((next[i].ToId, targets[i].ToId));
                }
            }
            Map(_graphView.EntryGraph, _entryDisplay, false);
            Map(_graphView.ConfirmGraph, _confirmDisplay, true);
        }

        private static string SerializeForTextTab(ChainGraph graph)
        {
            if (graph == null || !ChainGraphDumper.HasContent(graph)) return "";
            var converted = GraphToAst.Convert(graph);
            return converted.Success ? ChainSerializer.SerializeFormatted(converted.Root) : null;
        }

        /// <summary>
        /// 2026-09-01 v3：CSV 紧凑文本 → 编辑器格式化文本。
        /// 用于切行加载时把 CSV 原文（紧凑）转为格式化形式（含换行 + 4 空格缩进）。
        /// 解析失败（半成品/手写非链式语法）时保留原样，不强行格式化。
        /// </summary>
        private static string FormatTextForEditor(string csvText)
        {
            if (string.IsNullOrWhiteSpace(csvText)) return csvText ?? "";
            var parsed = ChainParser.Parse(csvText);
            if (!parsed.Success || parsed.Root == null) return csvText;
            return ChainSerializer.SerializeFormatted(parsed.Root);
        }

        private void HandlePromotionRequest()
        {
            if (EditorApplication.isPlaying) return; // R10：运行时锁定编辑
            var row = CurrentRow;
            if (row == null) return;

            var form = RowPromotion.DetermineForm(row.Command);
            if (form == RowForm.Custom) return; // 已是定制行

            if (!RowPromotion.ConfirmPromotion(form)) return;

            // 2026-08-28：提升时也按 Char 列填写状态过滤——避免把全 5 槽模板
            // 写回 Command 列（与"只生成用户用到的槽位"原则一致）。
            row.Command = RowPromotion.BuildPromotedText(row.Command, CollectFilledSlots(row));
            _isDirty = true;
            RefreshAll();
            PushUndoSnapshot("提升为定制行");
        }

        private void ResetToTemplate()
        {
            if (EditorApplication.isPlaying) return; // R10：运行时锁定编辑
            var row = CurrentRow;
            if (row == null) return;
            if (!_textChain.Flush() || !TryBuildCommand(out string proposed, out _) ||
                RowPromotion.DetermineForm(proposed) != RowForm.Custom) return;

            if (!RowPromotion.ConfirmReset()) return;

            row.Command = RowPromotion.StripSystemCommands(proposed);
            _isDirty = true;
            RefreshAll();
            PushUndoSnapshot("重置回模板");
        }

        private void HandleJumpToColumn(string column)
        {
            var row = CurrentRow;
            if (row == null || string.IsNullOrEmpty(column)) return;

            EditorUtility.DisplayDialog("数据列",
                $"行 {row.Id} 的 {column} 列当前值：\n\n" +
                (_graphView.LineContext?.GetColumn(column) ?? "(空)") + "\n\n" +
                "数据列请在 Excel 中编辑——Command 列归本编辑器，其余列归表格，" +
                "两者互不覆盖。", "好");
        }

        // ==================== 撤销 / 剪贴板 ====================

        /// <summary>构造当前状态快照（图转储 + 位置）。</summary>
        private GraphUndoStack.Snapshot BuildSnapshot(string label)
        {
            return new GraphUndoStack.Snapshot
            {
                EntryGraphDump = ChainGraphDumper.Dump(_graphView.EntryGraph),
                ConfirmGraphDump = ChainGraphDumper.Dump(_graphView.ConfirmGraph),
                UnassignedGraphDump = ChainGraphDumper.Dump(_graphView.UnassignedGraph),
                Positions = _graphView.CollectPositions(),
                TemplateCollapsed = true,
                SyntheticTemplate = _syntheticTemplate,
                RowCommand = CurrentRow.Command,
                Draft = _textChain.GetFullText(),
                Label = label,
            };
        }

        private void PushUndoSnapshot(string label)
        {
            if (_graphView == null || CurrentRow == null) return;

            _undoStack.Push(BuildSnapshot(label));
            RefreshHistory();
        }

        private void HandleNodeDragGestureStarted()
        {
            if (_isRestoring || _graphView == null || CurrentRow == null) return;
            _pendingDragSnapshot = BuildSnapshot("移动节点");
            _dragMoved = false;
        }

        private void HandleNodesMoved()
        {
            if (_isRestoring) return;
            _dragMoved = _positionsDirty = true;
            SchedulePositionSaveDebounced();
        }

        private void FinishNodeDragGesture()
        {
            if (!_isRestoring && _dragMoved && _pendingDragSnapshot != null)
                PushUndoSnapshot("移动节点");
            _pendingDragSnapshot = null;
            _dragMoved = false;
        }

        /// <summary>
        /// R13：拖动结束后的位置落盘防抖。捕获拖动的行引用，触发时校验仍是
        /// 当前行才写——切行已由 <see cref="SelectRow"/> 立即保存旧行位置，
        /// 防抖到期时若已切走则不再重复写（避免用新行视图污染旧行缓存）。
        /// </summary>
        private void SchedulePositionSaveDebounced()
        {
            if (_graphView == null || string.IsNullOrEmpty(_csvPath)) return;
            var row = CurrentRow;
            if (row == null) return;

            if (_posSaveDebounce != null && _posSaveDebounce.isActive)
                _posSaveDebounce.Pause();

            _posSaveDebounce = _graphView.schedule.Execute(() =>
            {
                if (ReferenceEquals(CurrentRow, row)) SavePositionsOnly(row);
            }).StartingIn(1000);
        }

        private void PerformUndo()
        {
            if (EditorApplication.isPlaying || CurrentRow == null) return;
            if (_draftLocked) { _textChain.EditHistory(false); RefreshHistory(); return; }
            FinishNodeDragGesture();
            _textChain?.Flush();
            if (!string.IsNullOrEmpty(_textParseError)) return;

            var snapshot = _undoStack.Undo();
            if (snapshot == null) return;
            RestoreSnapshot(snapshot);
        }

        private void PerformRedo()
        {
            if (EditorApplication.isPlaying || CurrentRow == null) return;
            if (_draftLocked) { _textChain.EditHistory(true); RefreshHistory(); return; }
            FinishNodeDragGesture();
            _textChain?.Flush();
            if (!string.IsNullOrEmpty(_textParseError)) return;

            var snapshot = _undoStack.Redo();
            if (snapshot == null) return;
            RestoreSnapshot(snapshot);
        }

        private void RestoreSnapshot(GraphUndoStack.Snapshot snapshot)
        {
            // R7 吸收（行为树编辑器成熟做法）：Undo/Redo 重建期间禁止并发编辑——
            // 若用户恰在拖动节点/连线下按 Ctrl+Z，graphViewChanged 会与 Rebuild 竞态，
            // 产生"撤销后视图又被旧操作污染"的错乱。
            _isRestoring = true;
            try
            {
                _graphView.Rebuild(ChainGraphDumper.Restore(snapshot.EntryGraphDump),
                    ChainGraphDumper.Restore(snapshot.ConfirmGraphDump), snapshot.Positions,
                    frameAll: false, unassignedGraph: ChainGraphDumper.Restore(snapshot.UnassignedGraphDump));
                CurrentRow.Command = snapshot.RowCommand;
                _syntheticTemplate = snapshot.SyntheticTemplate;
                _isDirty = _positionsDirty = true;
                _textParseError = null;
                _textChain.SetTexts(snapshot.Draft, "", true);
                _entryDisplay = _textChain.GetEntryText();
                _confirmDisplay = _textChain.GetConfirmText();
                IndexCommands();
                SetDraftLock(false);
                Validate();
                UpdateHeaderAndStatus();
            }
            finally
            {
                _isRestoring = false;
            }
        }

        private void CopyChain()
        {
            if (_graphView == null) return;

            ChainClipboard.Copy(
                SerializeGraphSafe(_graphView.EntryGraph),
                SerializeGraphSafe(_graphView.ConfirmGraph));

            ShowNotification(new GUIContent("已复制命令链"));
        }

        private void PasteChain()
        {
            if (CurrentRow == null) return;

            if (!_textChain.Flush() || EditorApplication.isPlaying) return;
            if (_graphView.UnassignedCount > 0)
            {
                ShowNotification(new GUIContent("请先连接或删除待连接节点"));
                return;
            }
            if (!ChainClipboard.ValidatePasteContent(out string error))
            {
                EditorUtility.DisplayDialog("无法粘贴", error, "好");
                return;
            }

            ChainClipboard.TryPaste(out string entry, out string confirm);

            // 2026-09-04：粘贴的链没有出口段时兜底默认出口段 nextline()
            // （与 RefreshAll 的视图合成、SaveCurrentRow 的保存兜底一致）。
            if (string.IsNullOrWhiteSpace(confirm)) confirm = "nextline()";

            // R13：粘贴传当前视图位置（而非 null）——能匹配上的旧节点保持原位，
            // 粘贴引入的新节点由分层匹配插位摆放，不再触发全量重排。
            if (!new RowCommandText(RowCommandText.Compose(entry, confirm)).TryParse(out _, out _, out _, out string issue))
            {
                EditorUtility.DisplayDialog("无法粘贴", issue, "好");
                return;
            }
            _graphView.Rebuild(BuildGraph(entry, isConfirm: false),
                BuildGraph(confirm, isConfirm: true), _graphView.CollectPositions(), true,
                RowPromotion.DetermineForm(CurrentRow.Command) != RowForm.Custom,
                frameAll: false);

            // 粘贴是显式编辑：进入段不再是视图合成模板（否则保存走早退分支，粘贴内容不落盘）
            _syntheticTemplate = false;

            // 2026-09-04：粘贴后同步文本编辑器（与 HandleGraphChanged 的双向联动一致）
            HandleGraphChanged();

        }

        private void HandleShortcuts(KeyDownEvent evt)
        {
            if (!evt.ctrlKey && !evt.commandKey) return;

            // 2026-08-28：焦点在文本框时把快捷键留给文本编辑
            // （Ctrl+Z 撤销文本、Ctrl+C 复制选区）——否则在 Inspector 参数框里
            // 打字途中按 Ctrl+Z 会把整张图回退，输入内容反而没撤销，非常惊悚。
            var focus = rootVisualElement?.focusController?.focusedElement as VisualElement;
            if (_textChain.HasFocus || focus is TextField || focus?.GetFirstAncestorOfType<TextField>() != null ||
                focus is IntegerField || focus?.GetFirstAncestorOfType<IntegerField>() != null) return;
            if (EditorApplication.isPlaying || _draftLocked) return;

            switch (evt.keyCode)
            {
                case KeyCode.Z: if (evt.shiftKey) PerformRedo(); else PerformUndo(); evt.StopPropagation(); break;
                case KeyCode.Y: PerformRedo(); evt.StopPropagation(); break;
                case KeyCode.C: HandleCopyShortcut(); evt.StopPropagation(); break;
                case KeyCode.V: HandlePasteShortcut(); evt.StopPropagation(); break;
                case KeyCode.S: SaveCurrentRow(); evt.StopPropagation(); break;
            }
        }

        /// <summary>
        /// Ctrl+C 智能分发（2026-08-27 问题 2）：选中了命令节点 → 复制节点（含相对位置）；
        /// 无选中 → 复制整链（原行为）。
        /// </summary>
        private void HandleCopyShortcut()
        {
            if (_graphView == null) return;

            var payloads = _graphView.CopySelectedNodes();
            if (payloads.Count > 0)
            {
                ChainClipboard.CopyNodes(payloads);
                ShowNotification(new GUIContent($"已复制 {payloads.Count} 个节点"));
            }
            else
            {
                CopyChain();
            }
        }

        /// <summary>
        /// Ctrl+V 智能分发：剪贴板是节点级 → 粘贴节点（画布中心，按复制的相对布局还原）；
        /// 链级 → 粘贴整链（原行为）。
        /// </summary>
        private void HandlePasteShortcut()
        {
            if (_graphView == null) return;

            if (ChainClipboard.HasNodeContent() &&
                ChainClipboard.TryPasteNodes(out var payloads))
            {
                PasteNodes(payloads);
            }
            else
            {
                PasteChain();
            }
        }

        /// <summary>
        /// 粘贴节点：落到画布中心（连续粘贴逐次偏移，避免叠在同一位置），
        /// 按复制时记录的相对位置还原布局。泳道取当前选中节点所在泳道（无选中进进入段）。
        ///
        /// <para>
        /// 2026-08-28 修复（粘贴事务化）：旧实现里 PasteNodesAt 的
        /// _suppressChangeEvents 挡不住 CreateCommandNode 直接触发的
        /// OnGraphChanged——粘贴 N 个节点产生 N+1 条 Undo 快照（InsertAfter
        /// 再加一条），按一次 Ctrl+Z 只消掉一个节点，用户感觉"撤销失灵"。
        /// 现在批量操作全部静默（notifyChange: false），统一收尾一次
        /// HandleGraphChanged = 一条快照，一次 Ctrl+Z 完整回退整个粘贴。
        /// </para>
        ///
        /// <para>
        /// 粘贴单节点且复制源仍选中时自动接入链中（InsertAfter 串接），
        /// 避免粘贴出的孤立节点因"未连接"无法保存。
        /// </para>
        /// </summary>
        private void PasteNodes(List<RowGraphView.NodePastePayload> payloads)
        {
            if (CurrentRow == null || payloads == null || payloads.Count == 0) return;

            bool isConfirm = false;
            CommandNodeView sourceNode = null;
            foreach (var selectable in _graphView.selection)
            {
                if (selectable is CommandNodeView cv)
                {
                    isConfirm = cv.IsConfirmChain;
                    if (sourceNode == null) sourceNode = cv;
                }
            }

            // 连续粘贴逐次偏移落点（循环上限，避免偏出视野）
            Vector2 center = _graphView.GetViewCenterCanvas() +
                             new Vector2(_pasteCount * 24f, _pasteCount * 24f);
            _pasteCount = (_pasteCount + 1) % 8;

            // 静默粘贴 + 静默串接，最后统一触发一次变更
            var created = _graphView.PasteNodesAt(payloads, center, isConfirm, notifyChange: false);

            if (created.Count == 1 && sourceNode != null)
            {
                _graphView.InsertAfter(sourceNode, created[0], notifyChange: false);
            }

            if (created.Count > 0)
            {
                HandleGraphChanged();
                ShowNotification(new GUIContent($"已粘贴 {created.Count} 个节点"));
            }
        }

        // ==================== 保存 ====================

        private bool TryBuildCommand(out string command, out string error)
        {
            var row = CurrentRow;
            command = null;
            error = _textParseError;
            if (row == null || error != null) return false;
            if (_graphView.UnassignedCount != 0)
            {
                error = "还有命令块待连接";
                return false;
            }
            if (!TrySerialize(_graphView.EntryGraph, out string entry, out error) ||
                !TrySerialize(_graphView.ConfirmGraph, out string confirm, out error)) return false;
            if (_syntheticTemplate)
            {
                SplitCommandColumn(row.Command, out string source, out _);
                string template = DefaultPerformanceTemplate.BuildText(source, CollectFilledSlots(row));
                if (NormalizeChain(entry) == NormalizeChain(template)) entry = source;
            }
            if (string.IsNullOrWhiteSpace(confirm)) confirm = "nextline()";
            SplitCommandColumn(_savedCommand, out var original, out var exit);
            // Formatting, layout and a full undo must not promote a row or add a synthetic exit.
            if (NormalizeChain(entry) == NormalizeChain(original) &&
                NormalizeChain(confirm) == NormalizeChain(string.IsNullOrEmpty(exit) ? "nextline()" : exit))
                command = _savedCommand;
            else command = RowCommandText.Compose(entry, confirm);
            return new RowCommandText(command).TryParse(out _, out _, out _, out error);
        }

        private void SaveCurrentRow(bool skipMirrorWriteBack = false)
        {
            _lastSaveSucceeded = false;
            if ((EditorApplication.isPlaying && !skipMirrorWriteBack) || CurrentRow == null || string.IsNullOrEmpty(_csvPath)) return;
            if (!_textChain.Flush() || _textParseError != null)
            {
                ShowIssues();
                return;
            }
            var row = CurrentRow;
            Validate();
            if ((_entryValidation?.HasFatal ?? false) || (_confirmValidation?.HasFatal ?? false))
            {
                EditorUtility.DisplayDialog("无法保存", BuildIssueSummary(), "好");
                return;
            }
            if (!TryBuildCommand(out string command, out string error))
            {
                EditorUtility.DisplayDialog("无法保存", error, "好");
                return;
            }
            AutoExcelConverter.SuspendForSeconds(2);
            if (!TryWriteCsv(command, out bool changed, out error))
            {
                if (EditorUtility.DisplayDialog("未写入 · 草稿仍在", error, "复制草稿", "继续编辑"))
                    EditorGUIUtility.systemCopyBuffer = _textChain.GetFullText();
                return;
            }
            _lastSaveSucceeded = true;
            _savedCommand = command;
            _isDirty = hasUnsavedChanges = false;
            if (changed)
            {
                _mirrors.RemoveAll(x => x.Path == _csvPath && x.Id == row.Id);
                _mirrors.Add(new PendingMirror { Path = _csvPath, Id = row.Id, Command = command });
                row.Command = command;
                _syntheticTemplate = RowPromotion.DetermineForm(command) != RowForm.Custom;
            }
            if (!skipMirrorWriteBack && changed) RetryMirror(_mirrors.Count - 1);
            ShowMirrorStatus();
            SavePositionsOnly(row);
            // Retain the caret, local undo and viewport. A changed implicit template
            // needs rebuilding only if the saved row now has a different expansion.
            if (changed && _syntheticTemplate)
            {
                SplitCommandColumn(command, out var source, out _);
                string expected = DefaultPerformanceTemplate.BuildText(source, CollectFilledSlots(row));
                if (NormalizeChain(_entryDisplay) != NormalizeChain(expected)) RefreshAll();
            }
            UpdateHeaderAndStatus();
            string note = changed ? "已保存到 CSV" : "命令未变，保留原文";
            if (_mirrors.Count > 0) note += $" · Excel 待同步 {_mirrors.Count} 行";
            ShowNotification(new GUIContent(note));
        }

        private void RetryMirrors()
        {
            if (EditorApplication.isPlaying) return;
            for (int i = _mirrors.Count - 1; i >= 0; i--) RetryMirror(i);
            ShowMirrorStatus();
        }

        private void RetryMirror(int index)
        {
            var task = _mirrors[index];
            if (ExcelToCsvConverter.TryMirrorRowCommand(task.Path, task.Id, task.Command))
                _mirrors.RemoveAt(index);
        }

        private void ShowMirrorStatus()
        {
            _retryButton.text = $"重试 Excel ({_mirrors.Count})";
            _retryButton.style.display = _mirrors.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            _retryButton.SetEnabled(!EditorApplication.isPlaying);
        }

        private void RunCurrentRow()
        {
            var row = CurrentRow;
            if (row == null || string.IsNullOrWhiteSpace(row.Id) || string.IsNullOrEmpty(_csvPath)) return;
            if (!_textChain.Flush() || _textParseError != null) { ShowIssues(); return; }
            if (_isDirty)
            {
                SaveCurrentRow();
                if (!_lastSaveSucceeded) return;
            }
            if (!ScriptLaunch.TryRun(_csvPath,row.Id,out string error))
            {
                ShowNotification(new GUIContent(error));
                return;
            }
            ShowNotification(new GUIContent($"从 {_scriptName} · {row.Id} 试玩"));
        }

        /// <summary>切换命令链文本侧边栏的折叠/展开（EditorPrefs 持久化偏好）。</summary>
        private void ToggleTextChainColumn()
        {
            bool collapsed = !EditorPrefs.GetBool(PrefsKeyTextChainCollapsed, false);
            EditorPrefs.SetBool(PrefsKeyTextChainCollapsed, collapsed);
            ApplyViewMode();
        }

        private void ApplyViewMode()
        {
            if (_textChainColumn == null || _graphView == null) return;
            int mode = EditorPrefs.GetInt(PrefsKeyViewMode, 0);
            bool textFocus = mode == 1;
            bool graphFocus = mode == 2;
            minSize = new Vector2(mode == 0 ? 1080 : 620, 560);
            bool showPalette = !textFocus;
            bool showGraph = !textFocus;
            bool showText = textFocus || (!graphFocus && !EditorPrefs.GetBool(PrefsKeyTextChainCollapsed, false));

            _paletteColumn.style.display = showPalette ? DisplayStyle.Flex : DisplayStyle.None;
            _paletteDivider.style.display = showPalette ? DisplayStyle.Flex : DisplayStyle.None;
            _graphView.style.display = showGraph ? DisplayStyle.Flex : DisplayStyle.None;
            _textChainColumn.style.display = showText ? DisplayStyle.Flex : DisplayStyle.None;
            _textDivider.style.display = mode == 0 && showText ? DisplayStyle.Flex : DisplayStyle.None;
            _inspectorColumn.style.display = textFocus ? DisplayStyle.None : DisplayStyle.Flex;
            _inspectorDivider.style.display = textFocus ? DisplayStyle.None : DisplayStyle.Flex;
            _textChainColumn.style.width = textFocus
                ? new StyleLength(StyleKeyword.Auto)
                : new StyleLength(Mathf.Clamp(EditorPrefs.GetFloat(PrefsKey + ".TextW", 360f), 240f, 760f));
            _textChainColumn.style.flexGrow = textFocus ? 1 : 0;
            _textChainColumn.style.flexShrink = textFocus ? 1 : 0;

            if (_viewModeButton != null)
                _viewModeButton.text = textFocus ? "文本专注" : graphFocus ? "节点专注" : "分屏";
            if (_toggleTextChainButton != null)
            {
                _toggleTextChainButton.SetEnabled(mode == 0);
                _toggleTextChainButton.text = showText ? "▶▶" : "◀◀";
                _toggleTextChainButton.tooltip = showText ? "折叠文本栏" : "展开文本栏";
            }
        }

        private void SavePositionsOnly(CsvRow row)
        {
            if (!_positionsDirty || row == null || _graphView == null || EditorApplication.isPlaying) return;
            _posSaveDebounce?.Pause();
            GraphPosStore.Save(_csvPath, row.Id, _graphView.CollectPositions(), true);
            _positionsDirty = false;
        }

        private void HandlePositionsRelayouted()
        {
            if (EditorApplication.isPlaying || CurrentRow == null) return;
            _positionsDirty = true;
            PushUndoSnapshot("整理布局");
            SavePositionsOnly(CurrentRow);
        }

        private static bool TrySerialize(ChainGraph graph, out string text, out string error)
        {
            text = "";
            error = null;

            if (graph == null || graph.NodeCount == 0) return true;

            var converted = GraphToAst.Convert(graph);
            if (!converted.Success)
            {
                error = "图结构无法分解为命令链：\n" + string.Join("\n", converted.Errors);
                return false;
            }
            if (converted.Root == null) return true;

            var serialized = ChainSerializer.SerializeAndVerify(converted.Root);
            if (!serialized.Success)
            {
                error = "序列化自校验失败（这属于内部错误，请反馈）：\n" +
                        string.Join("\n", serialized.Errors);
                return false;
            }

            text = serialized.Text;
            return true;
        }

        /// <summary>
        /// 命令链文本的规范化形式（解析 → 紧凑序列化）——比较两段文本语义是否等价。
        /// 解析失败返回 null（不会与任何规范化文本相等，防御性不相等处理）。
        /// </summary>
        private static string NormalizeChain(string text) => RowCommandText.Normalize(text);

        private string BuildIssueSummary()
        {
            var lines = new List<string>();
            foreach (var result in new[] { _entryValidation, _confirmValidation })
            {
                if (result == null) continue;
                foreach (var issue in result.Issues)
                {
                    if (issue.Level != ChainGraphIssueLevel.Fatal) continue;
                    lines.Add("· " + issue.Message);

                    // 2026-08-27：明确列出问题节点的命令名（让用户能定位），
                    // 而不是只给 ID。issue.NodeIds 是 ChainGraphNode 的 id 数组。
                    if (issue.NodeIds != null && issue.NodeIds.Count > 0)
                    {
                        var names = new List<string>();
                        foreach (var nid in issue.NodeIds)
                        {
                            var nv = _graphView != null
                                ? _graphView.GetNodeViewForValidation(nid)
                                : null;
                            string label = nv?.Data?.CommandName ?? nid;
                            names.Add(label);
                        }
                        lines.Add("    ↳ " + string.Join("、", names));
                    }
                }
            }
            return string.Join("\n", lines);
        }

        /// <summary>
        /// 原子写 CSV：写临时文件后替换，避免 <c>AutoExcelConverter</c> 的 2 秒轮询
        /// 读到半写文件。轮询恰好撞上写入的概率不高，但一旦发生就是数据损坏，
        /// 而原子写的成本只是多一次文件移动。
        /// </summary>
        private bool TryWriteCsv(string command, out bool changed, out string error)
        {
            changed = false;
            error = null;
            try
            {
                var disk = new RowScriptDocument(_csvPath);
                string id = CurrentRow.Id;
                if (!disk.ReplaceCommand(_header, id, _savedCommand, command)) return true;
                ExcelToCsvConverter.PrepareRowEdit(_csvPath, id, _savedCommand);
                disk.Commit();
                changed = true;
                try { AssetDatabase.ImportAsset(_csvPath); }
                catch (Exception e) { Debug.LogWarning("CSV 已写入，资产刷新失败 " + e.Message); }
                return true;
            }
            catch (Exception e) { error = e.Message; return false; }
        }

        private bool ConfirmDiscardIfDirty()
        {
            _textChain?.Flush();
            if (!_isDirty) return true;

            int choice = EditorUtility.DisplayDialogComplex(
                "当前行有未保存的修改",
                "切换行会丢弃这些修改。要先保存吗？",
                "保存并切换", "取消", "放弃修改");

            switch (choice)
            {
                case 0: SaveCurrentRow(); return _lastSaveSucceeded;
                case 2:
                    if (CurrentRow != null) CurrentRow.Command = _savedCommand;
                    _isDirty = false;
                    _textParseError = null;
                    hasUnsavedChanges = false;
                    return true;
                default: return false;
            }
        }
    }
}
