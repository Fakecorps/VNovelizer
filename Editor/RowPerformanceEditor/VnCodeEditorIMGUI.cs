using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace VNovelizer.Editor.RowPerformanceEditor
{
    /// <summary>IMGUI command buffer with local selection, keyboard editing and undo.</summary>
    public class VnCodeEditorIMGUI
    {
        // ---------------- 配置 ----------------

        public int FontSize = 12;
        public bool ReadOnly;

        /// <summary>当前画布节点在显示文本中的起始位置。</summary>
        public int SelectedOffset = -1;
        public int ErrorOffset = -1;

        /// <summary>
        /// R10：Play 模式置 true——双击命令 = 重播（而非选词），
        /// 且不响应键盘编辑（运行时锁定编辑）。
        /// </summary>
        public bool RuntimeReplayMode;

        /// <summary>R10：运行时命令高亮区间（命令全文偏移 → 状态），由 Window 每帧注入。</summary>
        private readonly List<RuntimeHighlightSpan> _runtimeSpans = new List<RuntimeHighlightSpan>();
        private Dictionary<int, int> _runtimeSourcePositions = new Dictionary<int, int>();

        public void SetRuntimePositionMap(Dictionary<int, int> positions)
        {
            _runtimeSourcePositions = positions ?? new Dictionary<int, int>();
        }

        private struct RuntimeHighlightSpan
        {
            public int Start;      // 命令在全文中的起始偏移（= AST Position）
            public int Length;     // 命令文本长度（含括号与参数）
            public RuntimeNodeState State;
        }

        /// <summary>文本被用户编辑（每次改动立即触发；外部做防抖）。</summary>
        public event Action<string> OnTextChanged;
        public event Action OnFindRequested;

        /// <summary>焦点从本编辑器移出。外部可在此做规范化回填 —— 打字期间不能回填。</summary>
        public event Action OnFocusLost;

        /// <summary>
        /// 用户单击落在某条命令范围内时触发（2026-09-03 新增）。
        /// 参数：(是否出口段, 命令名, 参数原文)。外部（细节栏）据此展示命令信息；
        /// 文本与图不同步（命令不在图中）时由外部静默忽略。
        /// </summary>
        public event Action<bool, string, string> OnCommandClicked;

        /// <summary>
        /// R10 重播：Play 模式（<see cref="RuntimeReplayMode"/> = true）下双击命令时触发。
        /// 参数：(命令在全文中的起始偏移 = 源 Position, 是否出口段)。
        /// </summary>
        public event Action<int, bool> OnCommandDoubleClicked;

        public event Action OnGotoRequested;
        public event Action OnFormatRequested;
        public event Action OnCompleteRequested;
        public event Action<int> OnZoom;
        public event Action<int> OnCommandPositionClicked;
        public bool Locked => RuntimeReplayMode || ReadOnly;
        public int Cursor => _cursor;
        public int LineNumber { get { EnsureLayout(0); return IndexToLine(_cursor) + 1; } }
        public int ColumnNumber { get { EnsureLayout(0); return IndexToColumn(_cursor) + 1; } }
        public string SelectedText => HasSelection ? _text.Substring(SelStart, SelEnd - SelStart) : "";
        private bool _focusRequested;
        public void RequestFocus() => _focusRequested = true;
        public void Select(int anchor, int cursor)
        {
            _selectAnchor = anchor;
            _cursor = cursor;
            ClampCursor();
            _desiredColumn = -1;
            _lastEditTicks = 0;
            EnsureLayout(0);
            EnsureCursorVisible();
        }

        public void SetFontSize(int size)
        {
            FontSize = Mathf.Clamp(size, 10, 22);
            _stylesReady = false;
            _lineAdvanceValid = false;
            _widths.Clear();
            _maxWidth = -1;
        }

        /// <summary>
        /// 是否持有键盘焦点。外部（如规范化回填）据此判断能否安全覆写文本：
        /// 用户正在编辑器里打字时覆写 = 光标乱跳 + 正在输入的字符被吃掉。
        /// </summary>
        public bool HasFocus => _hasFocus;

        // ---------------- 状态 ----------------

        private string _text = "";
        private int _cursor;        // 光标字符索引
        private int _selectAnchor;  // 选区锚点（= _cursor 表示无选区）

        private Vector2 _scroll;
        private float _viewportWidth;
        private float _viewportHeight;
        private int _controlId;
        private bool _hasFocus;

        // 期望列（上下移动时保持，跨越长短行不丢列）
        private int _desiredColumn = -1;

        // ---------------- 布局缓存 ----------------

        private readonly List<string> _lines = new List<string>();
        private readonly List<int> _lineStarts = new List<int>();
        private readonly List<List<Token>> _lineTokens = new List<List<Token>>();
        private bool _layoutDirty = true;

        // 2026-09-01 v3：移除自动换行（RebuildRows / FindWrapLength / VisualRow）。
        // 改为按 _text 中的 '\n' 显式切行 —— 显示由 ChainSerializer.SerializeFormatted
        // 提供的格式化文本（含换行 + 4 空格缩进），编辑器不再做宽度折行。
        // 长行（如命令参数含长字符串）会溢出，但用户可手动加 '\n' 控制。

        private GUIStyle _textStyle;
        private GUIStyle _gutterStyle;
        private bool _stylesReady;

        private float _lineHeight = 16f;

        private const float GutterWidth = 38f;
        private const float PadLeft = 6f;
        private const float PadTop = 4f;

        // ---------------- 字符 advance 宽度缓存（2026-09-01 v2 修复） ----------------
        // v1 用 EAW "CJK=2 列" 估算 * _charWidth 算 X，仍偏 —— 因为 Cascadia Mono 12pt
        // 字符 advance ≠ YaHei 12pt 字符 advance 的整数倍（实测比例 ≈ 1 : 1.22），按 EAW
        // 假定的整数倍会系统性偏。同时 token 实测 advance 累加 ≠ n × _charWidth，导致
        // token 之间出现空档。修复：每行用 GUIStyle.CalcSize 实测每个字符 advance width
        // 缓存到 _lineAdvanceX[]，所有 X 计算（光标 / 选区 / token 排版 / 换行 / 鼠标
        // 命中）都查这张表，与 GUI.Label 实际渲染完全一致。GC 控制：缓存按行复用，
        // 切行 / 改字时才重测（RebuildLayout 设 _lineAdvanceValid=false）。

        private float[] _lineAdvanceX;   // _lineAdvanceX[i] = line 第 i 个字符的 advance 起点 X（像素）
        private string _lineAdvanceSrc;
        private int _lineAdvanceN;        // _lineAdvanceX 有效长度 = line.Length + 1
        private bool _lineAdvanceValid;
        private readonly GUIContent _advanceProbe = new GUIContent();

        /// <summary>
        /// 测 line 每个字符的 advance width 缓存到 _lineAdvanceX。
        /// 同 line 重复调用直接返回；切行 / 改字后 RebuildLayout 会置 _lineAdvanceValid=false 强制重测。
        /// </summary>
        private readonly Dictionary<char, float> _widths = new Dictionary<char, float>();
        private float _maxWidth = -1;
        private void EnsureLineAdvance(string line)
        {
            if (_lineAdvanceValid && _lineAdvanceSrc == line && _lineAdvanceX != null) return;
            int n = line.Length;
            if (_lineAdvanceX == null || _lineAdvanceX.Length < n + 1)
                _lineAdvanceX = new float[Mathf.Max(64, n + 1)];
            _lineAdvanceX[0] = 0f;
            for (int i = 0; i < n; i++)
            {
                if (!_widths.TryGetValue(line[i], out float cw))
                {
                    _advanceProbe.text = line[i].ToString();
                    cw = _textStyle.CalcSize(_advanceProbe).x;
                    _widths[line[i]] = cw;
                }
                _lineAdvanceX[i + 1] = _lineAdvanceX[i] + cw;
            }
            _lineAdvanceSrc = line;
            _lineAdvanceN = n + 1;
            _lineAdvanceValid = true;
        }

        // ---------------- 撤销 / 重做（2026-09-01，参考 imstb_textedit.h） ----------------
        // 根因：原代码把 Ctrl+Z/Y 吞掉交给外部 GraphUndoStack 处理，但后者是图快照、
        // 且仅在 200ms 防抖后图变更时才记，**纯文本编辑根本无对应快照** → 用户输入
        // 字符后 Ctrl+Z 无效。修复：编辑器自管文本 undo 栈，与图 undo 完全解耦——
        // 文本快照即时入栈（不等防抖），撤销时文本先回退，200ms 后图自然重建。
        // 合并策略：与上次同向输入 < 500ms 合并为一条（避免每个字符一条）。

        private struct Snapshot
        {
            public string Text;
            public int Cursor;
            public int SelectAnchor;
        }

        private readonly List<Snapshot> _undo = new List<Snapshot>();
        private readonly List<Snapshot> _redo = new List<Snapshot>();
        private long _lastEditTicks;     // 上次编辑时间（用于合并窗口判定）
        private const int MaxHistory = 100;
        private const long MergeWindowTicks = 500 * TimeSpan.TicksPerMillisecond;

        /// <summary>编辑前入栈。连续输入（< 500ms）自动合并为一条。</summary>
        private int _nextTypingCursor = -1;
        private void RecordSnapshot(bool typing = false)
        {
            long now = DateTime.UtcNow.Ticks;
            bool merge = typing && !HasSelection && _nextTypingCursor == _cursor &&
                _undo.Count > 0 && now - _lastEditTicks < MergeWindowTicks;
            _nextTypingCursor = typing ? _cursor + 1 : -1;
            if (merge)
            {
                _lastEditTicks = now;
                return;
            }
            _undo.Add(new Snapshot
            {
                Text = _text,
                Cursor = _cursor,
                SelectAnchor = _selectAnchor,
            });
            while (_undo.Count > MaxHistory) _undo.RemoveAt(0);
            _lastEditTicks = now;
            _redo.Clear();
        }

        public bool CanUndo => _undo.Count > 0;
        public bool CanRedo => _redo.Count > 0;

        /// <summary>外部可调用（如 GraphUndoStack 的 Undo 联动），未禁用时也安全。</summary>
        public void Undo()
        {
            if (Locked || _undo.Count == 0) return;
            Snapshot snap = _undo[_undo.Count - 1];
            _undo.RemoveAt(_undo.Count - 1);

            _redo.Add(new Snapshot
            {
                Text = _text,
                Cursor = _cursor,
                SelectAnchor = _selectAnchor,
            });
            while (_redo.Count > MaxHistory) _redo.RemoveAt(0);

            _text = snap.Text;
            _cursor = snap.Cursor;
            _selectAnchor = snap.SelectAnchor;
            _layoutDirty = true;
            _lastEditTicks = 0;   // undo 后不立刻合并
            NotifyChanged();
        }

        public void Redo()
        {
            if (Locked || _redo.Count == 0) return;
            Snapshot snap = _redo[_redo.Count - 1];
            _redo.RemoveAt(_redo.Count - 1);

            _undo.Add(new Snapshot
            {
                Text = _text,
                Cursor = _cursor,
                SelectAnchor = _selectAnchor,
            });
            while (_undo.Count > MaxHistory) _undo.RemoveAt(0);

            _text = snap.Text;
            _cursor = snap.Cursor;
            _selectAnchor = snap.SelectAnchor;
            _layoutDirty = true;
            _lastEditTicks = 0;
            NotifyChanged();
        }

        // ---------------- 配色（与节点图/Inspector 深色主题一致） ----------------

        private static readonly Color ColBg = new Color(0.12f, 0.12f, 0.12f);
        private static readonly Color ColGutterBg = new Color(0.145f, 0.145f, 0.145f);
        private static readonly Color ColGutterText = new Color(0.43f, 0.43f, 0.43f);
        private static readonly Color ColPlain = new Color(0.85f, 0.85f, 0.85f);
        private static readonly Color ColCommand = new Color(0.435f, 0.722f, 0.91f);   // #6FB8E8
        private static readonly Color ColString = new Color(0.659f, 0.784f, 0.529f);   // #A8C887
        private static readonly Color ColNumber = new Color(0.91f, 0.784f, 0.498f);    // #E8C87F
        private static readonly Color ColOperator = new Color(1f, 0.467f, 0.667f);   // #FF77AA 粉色，2026-09-03 醒目化控制流分隔符 & / ->
        private static readonly Color ColPunct = new Color(0.43f, 0.43f, 0.43f);
        private static readonly Color ColSelection = new Color(0.29f, 0.565f, 0.886f, 0.35f);
        private static readonly Color ColCursor = new Color(0.95f, 0.95f, 0.95f);
        private static readonly Color ColCurrentLine = new Color(1f, 1f, 1f, 0.04f);
        private static readonly Color ColHighlight = new Color(1f, 0.706f, 0.329f);    // #FFB454

        // R10：运行时命令高亮背景（与节点三态同一色族：绿=运行过 / 蓝=正在运行 / 橙=执行指针）
        private static readonly Color ColExecuted = new Color(0.353f, 0.541f, 0.243f, 0.30f);  // #5A8A3E
        private static readonly Color ColRunning = new Color(0.29f, 0.565f, 0.851f, 0.35f);     // #4A90D9
        private static readonly Color ColPointer = new Color(0.847f, 0.659f, 0.29f, 0.35f);      // #D8A84A

        // 2026-09-03：合二为一后 @Confirm: 标记与出口段的视觉区分
        // @Confirm: 标记行整行用醒目橙色（复用 ColHighlight）
        // 出口段所有行（含 @Confirm: 行及之后）加一层淡紫底色做视觉分组
        private static readonly Color ColConfirmSectionBg = new Color(0.5f, 0.3f, 0.8f, 0.06f);

        // ---------------- 公开 API ----------------

        public string Text
        {
            get => _text;
            set
            {
                string v = Newlines(value);
                if (_text == v) return;
                _text = v;
                _layoutDirty = true;
                ClampCursor();
                ResetHistory();  // 2026-09-01：外部赋值（如加载 CSV）不视为可撤销编辑
            }
        }

        /// <summary>外部赋值时不触发 OnTextChanged（用于规范化回填）。
        /// 2026-09-01：<b>不清空撤销栈</b>——图重建的回填（同一逻辑单元的语义化修正）不应
        /// 让用户的撤销失效。切行 / 加载 CSV 等真正"换上下文"的场景由 TextChainEditor
        /// 显式调用 <see cref="ResetHistory()"/>。</summary>
        public void SetTextWithoutNotify(string value)
        {
            string v = Newlines(value);
            if (_text == v) return;
            _text = v;
            _layoutDirty = true;
            ClampCursor();
        }

        /// <summary>外部（如 TextChainEditor 切行 / 加载 CSV）显式清空撤销栈。</summary>
        public void ResetHistory()
        {
            _undo.Clear();
            _redo.Clear();
            _lastEditTicks = 0;
        }

        // ---------------- 主绘制入口 ----------------

        /// <summary>在给定矩形内绘制编辑器。由 IMGUIContainer 的 onGUIHandler 调用。</summary>
        public void OnGUI(Rect rect)
        {
            EnsureStyles();
            EnsureLayout(rect.width - GutterWidth - PadLeft * 2);
            if (rect.width > GutterWidth + 30 && rect.height > 30)
                DrawScrollbars(ref rect);
            _viewportWidth = Mathf.Max(0f, rect.width - GutterWidth - PadLeft * 2);
            _viewportHeight = rect.height;
            int previousCursor = _cursor;

            bool wasFocus = _hasFocus;
            _controlId = GUIUtility.GetControlID(FocusType.Keyboard, rect);

            Event e = Event.current;
            if (_focusRequested)
            {
                _focusRequested = false;
                GUIUtility.keyboardControl = _controlId;
            }

            // 点击获取焦点
            if (e.type == EventType.MouseDown && rect.Contains(e.mousePosition))
            {
                GUIUtility.keyboardControl = _controlId;
                _hasFocus = true;
                HandleMouseDown(rect, e);
                e.Use();
            }
            else if (e.type == EventType.MouseDrag && _hasFocus && _dragging)
            {
                HandleMouseDrag(rect, e);
                e.Use();
            }
            else if (e.type == EventType.MouseUp && _dragging)
            {
                _dragging = false;
                e.Use();
            }
            else if (e.type == EventType.ScrollWheel && rect.Contains(e.mousePosition))
            {
                if (e.control || e.command) OnZoom?.Invoke(e.delta.y < 0 ? 1 : -1);
                else Scroll((e.shift ? new Vector2(e.delta.y, 0f) : e.delta) * 14f);
                e.Use();
            }

            _hasFocus = GUIUtility.keyboardControl == _controlId;

            // 2026-09-03：启用 IME，让输入法 hotkey（如 Ctrl+Space 切换中英文）工作。
            //
            // 根因：VnCodeEditorIMGUI 是自绘 IMGUI 控件，Unity 不会自动识别为文本输入
            // 控件（不像 EditorGUILayout.TextField 那样会被 Unity 标记为 TextField）。
            // IME 默认是 Auto 模式（"选中文本字段时启用 IME，其他情况禁用"），所以本
            // 编辑器获得焦点时 IME 仍是禁用状态 —— IMM/TSF 层不处理 Ctrl+Space 等
            // 输入法 hotkey，导致用户无法切换输入法。
            //
            // 修复：编辑器获得焦点时强制启用 IME（IMECompositionMode.On），失去焦点
            // 时恢复 Auto（避免影响其他窗口的 IME 行为）。启用 IME 后，IMM/TSF 层会
            // 正确处理 Ctrl+Space，触发输入法切换。
            //
            // 参考：Unity 官方文档 Input.imeCompositionMode —— "默认情况下，Unity 会在
            // 文本字段中启用 IME 组合，而在其他情况下禁用它。但是，当您想要实现自己的
            // 输入 GUI 时，可以强制启用 IME。"
            if (_hasFocus)
            {
                if (Input.imeCompositionMode != IMECompositionMode.On)
                    Input.imeCompositionMode = IMECompositionMode.On;
            }
            else if (wasFocus && Input.imeCompositionMode != IMECompositionMode.Auto)
            {
                Input.imeCompositionMode = IMECompositionMode.Auto;
            }

            if (_hasFocus && e.type == EventType.KeyDown)
                HandleKeyDown(e);

            // 键盘编辑可能刚改过文本 → 绘制前必须让"逻辑行"与"可视行"再次对齐。
            // 否则会出现 _rows 还是旧的、_lineStarts 已经是新的，导致行索引越界。
            EnsureLayout(rect.width - GutterWidth - PadLeft * 2);
            if (_hasFocus && (previousCursor != _cursor || e.type == EventType.KeyDown))
                EnsureCursorVisible();

            // ---- 绘制 ----
            if (e.type == EventType.Repaint && rect.width > GutterWidth && rect.height > 0)
            {
                DrawBackground(rect);
                DrawConfirmSectionBackground(rect);
                DrawCurrentLine(rect);
                DrawSelection(rect);
                DrawRuntimeHighlights(rect);
                DrawTokens(rect);
                DrawGutter(rect);
                if (_hasFocus) DrawCursor(rect);

                // 焦点环
                if (_hasFocus)
                {
                    EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 1), ColCommand);
                    EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - 1, rect.width, 1), ColCommand);
                    EditorGUI.DrawRect(new Rect(rect.x, rect.y, 1, rect.height), ColCommand);
                    EditorGUI.DrawRect(new Rect(rect.xMax - 1, rect.y, 1, rect.height), ColCommand);
                }

            }
            if (wasFocus != _hasFocus)
            {
                _desiredColumn = -1;
                if (!_hasFocus)
                {
                        OnFocusLost?.Invoke();
                }
            }
        }

        // ---------------- 样式 ----------------

        private void EnsureStyles()
        {
            if (_stylesReady) return;
            _stylesReady = true;

            _textStyle = new GUIStyle(EditorStyles.label)
            {
                fontSize = FontSize,
                richText = false,
                alignment = TextAnchor.UpperLeft,
                wordWrap = false,         // 2026-09-03：单 token Label 不需要 wrap；
                                          //   wordWrap=true 会让 CalcSize 宽度略小于实际渲染宽度，
                                          //   加之 TextClipping.Clip，等宽字体的最后一个字符（如
                                          //   "showDialogue" 的 e）会被裁掉——而"showDialoguee"
                                          //   长度更大，1px 偏差影响不到，反而完整显示。
                clipping = TextClipping.Clip,
            };
            // 2026-09-01 v3：强制 padding = 0，否则 GUIStyle.CalcSize 返回的字符宽
            // 含 padding.left + padding.right，每字符累加多算 2×padding —— 光标 X
            // = 真实 advance + N×2×padding，越往后越偏右。token 间空档也由此引起。
            _textStyle.padding = new RectOffset(0, 0, 0, 0);
            _textStyle.margin = new RectOffset(0, 0, 0, 0);
            _textStyle.overflow = new RectOffset(0, 0, 0, 0);
            _textStyle.normal.textColor = ColPlain;
            _textStyle.active.textColor = ColPlain;
            _textStyle.focused.textColor = ColPlain;
            _textStyle.hover.textColor = ColPlain;

            _gutterStyle = new GUIStyle(EditorStyles.label)
            {
                fontSize = FontSize - 1,
                alignment = TextAnchor.UpperRight,
                wordWrap = false,
                clipping = TextClipping.Clip,
            };
            _gutterStyle.normal.textColor = ColGutterText;

            // 等宽字体：只赋给这两个局部 style，绝不碰 GUI.skin.font 全局状态
            Font mono = VnMonoFont.Get();
            if (mono != null)
            {
                _textStyle.font = mono;
                _gutterStyle.font = mono;
            }

            // 测量行高（仅 _lineHeight 用；字符宽度改为按行实测缓存 _lineAdvanceX[]）
            GUIContent probe = new GUIContent("M");
            _lineHeight = Mathf.Max(FontSize + 4f, _textStyle.CalcHeight(probe, 999f));
        }

        // ---------------- 布局 ----------------

        /// <summary>
        /// 保证逻辑行缓存是最新的。OnGUI 入口（常规）与事件处理之后（键盘刚改过文本时）调用。
        /// 2026-09-01 v3：移除自动换行，不再 RebuildRows；contentWidth 保留参数但不再使用。
        /// </summary>
        private void EnsureLayout(float contentWidth)
        {
            if (_layoutDirty) RebuildLayout();
            // 2026-09-01 v3：移除自动折行（RebuildRows / FindWrapLength / VisualRow 已删）
            // 编辑器按 _text 中的 '\n' 显式切行，行结构由 ChainSerializer.SerializeFormatted 提供
        }

        private void RebuildLayout()
        {
            _layoutDirty = false;
            _maxWidth = -1;
            _confirmIndex = ScriptParser.IndexOfConfirmToken(_text);
            _lineAdvanceValid = false;  // 2026-09-01 v2：每行实测缓存失效，下次绘制重测
            _lines.Clear();
            _lineStarts.Clear();
            _lineTokens.Clear();

            if (string.IsNullOrEmpty(_text))
            {
                _lines.Add("");
                _lineStarts.Add(0);
                _lineTokens.Add(new List<Token>());
                return;
            }

            int start = 0;
            for (int i = 0; i <= _text.Length; i++)
            {
                if (i == _text.Length || _text[i] == '\n')
                {
                    string line = _text.Substring(start, i - start);
                    _lines.Add(line);
                    _lineStarts.Add(start);
                    _lineTokens.Add(Tokenize(line, start));
                    start = i + 1;
                }
            }
        }

        // 索引 ↔ 行/列
        private int IndexToLine(int index)
        {
            int at = _lineStarts.BinarySearch(index);
            return at >= 0 ? at : Math.Max(0, ~at - 1);
        }

        private int IndexToColumn(int index)
        {
            int line = IndexToLine(index);
            return index - _lineStarts[line];
        }

        private int PosToIndex(int line, int column)
        {
            if (line < 0) return 0;
            if (line >= _lines.Count) return _text.Length;
            int col = Mathf.Clamp(column, 0, _lines[line].Length);
            return _lineStarts[line] + col;
        }

        // 屏幕坐标 → 字符索引（按可视行命中）
        private int ScreenToIndex(Rect rect, Vector2 mouse)
        {
            if (_lines.Count == 0) return 0;

            float localY = mouse.y - rect.y - PadTop + _scroll.y;
            int lineIdx = Mathf.FloorToInt(localY / _lineHeight);
            if (lineIdx < 0) lineIdx = 0;
            if (lineIdx >= _lines.Count) lineIdx = _lines.Count - 1;

            string line = _lines[lineIdx];
            int lineLen = line.Length;

            EnsureLineAdvance(line);

            float localX = mouse.x - rect.x - GutterWidth - PadLeft + _scroll.x;
            // 2026-09-01 v2：用 GUIStyle.CalcSize 实测的字符 advance 找最近列
            // 用 midX（字符像素中点）做距离判定，比右边界更符合 IDE 直觉
            for (int i = 0; i < lineLen; i++)
                if (localX < (_lineAdvanceX[i] + _lineAdvanceX[i + 1]) * .5f)
                    return _lineStarts[lineIdx] + i;
            return _lineStarts[lineIdx] + lineLen;
        }

        private bool _dragging;

        private void HandleMouseDown(Rect rect, Event e)
        {
            if (e.button != 0) return;

            int index = ScreenToIndex(rect, e.mousePosition);

            _lastEditTicks = 0;
            if (e.mousePosition.x < rect.x + GutterWidth || e.clickCount >= 3)
            {
                int line = IndexToLine(index);
                Select(_lineStarts[line], line + 1 < _lines.Count ? _lineStarts[line + 1] : _text.Length);
                return;
            }
            if (e.clickCount >= 2)  // 双击选词 / R10 重播
            {
                if (RuntimeReplayMode &&
                    TryGetCommandStartAt(index, out int replayPos, out bool replayConfirm))
                {
                    OnCommandDoubleClicked?.Invoke(replayPos, replayConfirm);
                    return;
                }
                SelectWordAt(index);
            }
            else
            {
                // Shift+点击：保持锚点不动，只把光标移过去 → 扩展/收缩选区
                // 直接点击：锚点与光标一起落到点击处 → 取消选区
                if (!e.shift) _selectAnchor = index;
                _cursor = index;

                // 2026-09-03：单击落点在命令范围内时通知外部展示该命令信息
                // （定位光标与查询信息互不冲突）；双击第二击不重复触发
                if (e.clickCount == 1) NotifyCommandAtCursor(index);
            }

            _dragging = true;
            _desiredColumn = -1;
        }

        /// <summary>单击落在某命令范围内时触发 <see cref="OnCommandClicked"/>（命令名/括号/参数均命中）。</summary>
        private void NotifyCommandAtCursor(int index)
        {
            if (TryGetCommandStartAt(index, out int pos, out _) && !RuntimeReplayMode)
                OnCommandPositionClicked?.Invoke(pos);
            if (!TryGetCommandRangeAt(index, out string cmd, out string args)) return;

            bool isConfirm = _confirmIndex >= 0 && index >= _confirmIndex;
            OnCommandClicked?.Invoke(isConfirm, cmd, args);
        }

        /// <summary>
        /// 查找覆盖 <paramref name="index"/> 的命令范围（行内 cmd(args)，含命令名与参数）。
        /// 行内词法扫描 + 括号匹配（跳过字符串内容，参数内可含嵌套括号）。
        /// 返回 false 表示该位置不属于任何完整命令（空白 / 操作符 / 括号未闭合等）。
        /// </summary>
        public bool TryGetCommandRangeAt(int index, out string commandName, out string args)
        {
            commandName = null;
            args = null;
            if (string.IsNullOrEmpty(_text)) return false;
            EnsureLayout(0);

            index = Mathf.Clamp(index, 0, _text.Length);
            int lineIdx = IndexToLine(index);
            string line = _lines[lineIdx];

            // @Confirm: 标记行没有命令
            if (line.Trim().Equals("@Confirm:", StringComparison.OrdinalIgnoreCase)) return false;

            int col = index - _lineStarts[lineIdx];

            int i = 0;
            while (i < line.Length)
            {
                // 跳到下一个标识符起点
                while (i < line.Length && !(char.IsLetter(line[i]) || line[i] == '_')) i++;
                if (i >= line.Length) break;

                int nameStart = i;
                while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;
                string name = line.Substring(nameStart, i - nameStart);

                // 标识符后（跳过空格）必须是 '(' 或 '{'（R11 choice 块）才是命令
                int j = i;
                while (j < line.Length && line[j] == ' ') j++;
                if (j >= line.Length) continue;
                bool isCurly = line[j] == '{';
                if (line[j] != '(' && !isCurly) continue;

                // 括号/大括号匹配：跳过字符串内部（含转义），参数可含嵌套括号与嵌套块
                int depth = 0;
                bool inString = false;
                int k = j;
                int argStart = j + 1;
                int argEnd = -1;
                while (k < line.Length)
                {
                    char c = line[k];
                    if (inString)
                    {
                        if (c == '\\') { k += 2; continue; }
                        if (c == '"') inString = false;
                        k++;
                        continue;
                    }
                    if (c == '"') { inString = true; k++; continue; }
                    if (c == '(' || c == '{') depth++;
                    else if (c == ')' || c == '}')
                    {
                        depth--;
                        if (depth == 0) { argEnd = k; break; }
                    }
                    k++;
                }
                if (argEnd < 0) return false; // 括号未在同一行闭合（编辑中间态）→ 不响应

                // 命中判定：点击列落在 [nameStart, argEnd]（含两端）
                if (col >= nameStart && col <= argEnd)
                {
                    commandName = name;
                    args = line.Substring(argStart, argEnd - argStart);
                    return true;
                }

                i = argEnd + 1;
            }

            return false;
        }

        /// <summary>
        /// R10：注入运行时命令高亮。state 为 null（该行未播放/退出 Play）时清空。
        /// 扫描当前文本全部命令区间，按运行时 Position 集合判定三态/指针。
        /// </summary>
        public void SetRuntimeHighlights(VNovelizer.Core.Diagnostics.LineNodeState state)
        {
            _runtimeSpans.Clear();
            if (state == null || string.IsNullOrEmpty(_text)) return;

            EnsureLayout(0f); // 确保 _lines/_lineStarts 是最新的（可能在 OnGUI 外调用）

            // 定位 @Confirm: 标记行
            int confirmLine = FindConfirmLine();
            for (int li = 0; li < _lines.Count; li++)
            {
                if (li == confirmLine) continue;
                bool isConfirm = confirmLine >= 0 && li > confirmLine;
                string line = _lines[li];

                foreach (var cmd in ScanCommandSpans(line))
                {
                    int absStart = _lineStarts[li] + cmd.NameStart;
                    if (!_runtimeSourcePositions.TryGetValue(absStart, out int sourcePosition)) continue;

                    var running = isConfirm ? state.ConfirmRunning : state.EntryRunning;
                    var executed = isConfirm ? state.ConfirmExecuted : state.EntryExecuted;
                    int pointer = isConfirm ? state.ConfirmPointer : state.EntryPointer;

                    RuntimeNodeState s = RuntimeNodeState.None;
                    if (running.Contains(sourcePosition)) s = RuntimeNodeState.Running;
                    else if (pointer == sourcePosition) s = RuntimeNodeState.Pointer;
                    else if (executed.Contains(sourcePosition)) s = RuntimeNodeState.Executed;

                    if (s == RuntimeNodeState.None) continue;
                    _runtimeSpans.Add(new RuntimeHighlightSpan
                    {
                        Start = absStart,
                        Length = cmd.ArgEnd - cmd.NameStart + 1,
                        State = s
                    });
                }
            }
        }

        /// <summary>行内命令区间（起始列与参数闭合列，含括号）。</summary>
        private struct CommandSpan
        {
            public int NameStart;
            public int ArgEnd;
        }

        /// <summary>扫描一行内全部完整命令（cmd(args)）的区间。括号匹配跳过字符串。</summary>
        private static List<CommandSpan> ScanCommandSpans(string line)
        {
            var result = new List<CommandSpan>();
            if (string.IsNullOrEmpty(line)) return result;

            int i = 0;
            while (i < line.Length)
            {
                while (i < line.Length && !(char.IsLetter(line[i]) || line[i] == '_')) i++;
                if (i >= line.Length) break;

                int nameStart = i;
                while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;

                int j = i;
                while (j < line.Length && line[j] == ' ') j++;
                if (j >= line.Length) continue;
                if (line[j] != '(' && line[j] != '{') continue; // R11：choice 块同样识别

                int depth = 0;
                bool inString = false;
                int k = j;
                bool closed = false;
                while (k < line.Length)
                {
                    char c = line[k];
                    if (inString)
                    {
                        if (c == '\\') { k += 2; continue; }
                        if (c == '"') inString = false;
                        k++;
                        continue;
                    }
                    if (c == '"') { inString = true; k++; continue; }
                    if (c == '(' || c == '{') depth++;
                    else if (c == ')' || c == '}')
                    {
                        depth--;
                        if (depth == 0) { closed = true; break; }
                    }
                    k++;
                }
                if (!closed) { i = j + 1; continue; } // 未闭合（编辑中间态）跳过

                result.Add(new CommandSpan { NameStart = nameStart, ArgEnd = k });
                i = k + 1;
            }
            return result;
        }

        /// <summary>定位覆盖 index 的命令全文起始偏移；返回 false 表示不在命令内。</summary>
        public bool TryGetCommandStartAt(int index, out int startPosition, out bool isConfirm)
        {
            startPosition = -1;
            isConfirm = false;
            if (string.IsNullOrEmpty(_text)) return false;

            if (!TryGetCommandRangeAt(index, out string cmdName, out _)) return false;
            if (string.IsNullOrEmpty(cmdName)) return false;

            int lineIdx = IndexToLine(index);
            string line = _lines[lineIdx];
            int col = index - _lineStarts[lineIdx];

            // 重扫该行找到包含 col 的命令 span
            foreach (var span in ScanCommandSpans(line))
            {
                if (col >= span.NameStart && col <= span.ArgEnd)
                {
                    int displayPosition = _lineStarts[lineIdx] + span.NameStart;
                    if (RuntimeReplayMode && !_runtimeSourcePositions.TryGetValue(displayPosition, out startPosition))
                        return false;
                    if (!RuntimeReplayMode) startPosition = displayPosition;
                    isConfirm = _confirmIndex >= 0 && displayPosition > _confirmIndex;
                    return true;
                }
            }
            return false;
        }

        private void HandleMouseDrag(Rect rect, Event e)
        {
            _cursor = ScreenToIndex(rect, e.mousePosition);
        }

        // ---------------- 键盘 ----------------

        private void HandleKeyDown(Event e)
        {
            bool shift = e.shift;
            bool ctrl = e.control || e.command;
            if (ctrl && HandleShortcut(e.keyCode, shift))
            {
                e.Use();
                return;
            }
            if (e.alt && (e.keyCode == KeyCode.UpArrow || e.keyCode == KeyCode.DownArrow))
            {
                MoveLines(e.keyCode == KeyCode.UpArrow ? -1 : 1);
                e.Use();
                return;
            }
            if (shift && e.alt && e.keyCode == KeyCode.F && !Locked)
            {
                OnFormatRequested?.Invoke();
                e.Use();
                return;
            }
            HandleNavigation(e, shift, ctrl);
        }

        private bool HandleShortcut(KeyCode key, bool shift)
        {
            switch (key)
            {
                case KeyCode.A: SelectAll(); break;
                case KeyCode.F: OnFindRequested?.Invoke(); break;
                case KeyCode.G: OnGotoRequested?.Invoke(); break;
                case KeyCode.C: DoCopy(); break;
                case KeyCode.X: if (!Locked) { DoCopy(); DeleteSelection(); } break;
                case KeyCode.V: if (!Locked) DoPaste(); break;
                case KeyCode.Z: if (shift) Redo(); else Undo(); break;
                case KeyCode.Y: Redo(); break;
                case KeyCode.Home: Select(shift ? _selectAnchor : 0, 0); break;
                case KeyCode.End: Select(shift ? _selectAnchor : _text.Length, _text.Length); break;
                case KeyCode.D: Duplicate(); break;
                case KeyCode.J: if (!Locked) OnCompleteRequested?.Invoke(); break;
                default: return false;
            }
            return true;
        }

        private void HandleNavigation(Event e, bool shift, bool ctrl)
        {
            switch (e.keyCode)
            {
                case KeyCode.LeftArrow: MoveHorizontal(-1, shift, ctrl); break;
                case KeyCode.RightArrow: MoveHorizontal(1, shift, ctrl); break;
                case KeyCode.UpArrow: MoveVertical(-1, shift); break;
                case KeyCode.DownArrow: MoveVertical(1, shift); break;
                case KeyCode.Home: MoveToLineEdge(-1, shift); break;
                case KeyCode.End: MoveToLineEdge(1, shift); break;
                case KeyCode.PageUp: MoveVertical(-PageSize, shift); break;
                case KeyCode.PageDown: MoveVertical(PageSize, shift); break;
                case KeyCode.Backspace: if (!Locked) Backspace(ctrl); break;
                case KeyCode.Delete:
                    if (!Locked)
                    {
                        if (HasSelection) DeleteSelection();
                        else DeleteRange(_cursor, ctrl ? WordBoundary(_cursor, 1) - _cursor : 1);
                    }
                    break;
                case KeyCode.Tab:
                    if (ctrl || e.alt || Locked) return;
                    Indent(shift);
                    break;
                case KeyCode.Return:
                case KeyCode.KeypadEnter: InsertLineBreak(); break;
                default:
                    if (Locked || ctrl || e.alt || char.IsControl(e.character)) return;
                    ReplaceSelection(e.character.ToString(), true);
                    break;
            }
            e.Use();
        }

        private int PageSize => Math.Max(1, (int)(_viewportHeight / _lineHeight) - 1);
        private const int TabSize = 4;
        private static string Newlines(string text) =>
            (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');

        public void Duplicate()
        {
            if (Locked) return;
            EnsureLayout(0);
            if (HasSelection)
            {
                string copy = SelectedText;
                int end = SelEnd;
                ApplyEdit(_text.Insert(end, copy), end, end + copy.Length);
                return;
            }
            int line = IndexToLine(_cursor);
            string insert = _lines[line] + "\n";
            ApplyEdit(_text.Insert(_lineStarts[line], insert), _cursor + insert.Length, _cursor + insert.Length);
        }

        public void MoveLines(int direction)
        {
            if (Locked || (direction != -1 && direction != 1)) return;
            EnsureLayout(0);
            int first = IndexToLine(SelStart), last = IndexToLine(SelEnd);
            if (last > first && SelEnd == _lineStarts[last]) last--;
            int other = direction < 0 ? first - 1 : last + 1;
            if (other < 0 || other >= _lines.Count) return;
            int delta = direction * (_lines[other].Length + 1);
            var lines = new List<string>(_lines);
            lines.RemoveAt(other);
            lines.Insert(direction < 0 ? last : first, _lines[other]);
            ApplyEdit(string.Join("\n", lines), _selectAnchor + delta, _cursor + delta);
        }

        public void Indent(bool outdent)
        {
            if (Locked) return;
            EnsureLayout(0);
            int first = IndexToLine(SelStart);
            int last = IndexToLine(SelEnd);
            if (last > first && SelEnd == _lineStarts[last]) last--;
            if (!outdent && !HasSelection)
            {
                ReplaceSelection(new string(' ', TabSize - IndexToColumn(_cursor) % TabSize));
                return;
            }

            // Map both ends from original offsets. A selection ending at the next line
            // boundary must not include that line or reverse direction after unindent.
            int Map(int point, int start, int remove, int insert) =>
                point < start ? 0 : insert - Math.Min(point - start, remove);
            int cursor = _cursor, anchor = _selectAnchor, previous = 0;
            var result = new StringBuilder(_text.Length + (last - first + 1) * TabSize);
            for (int i = first; i <= last; i++)
            {
                int start = _lineStarts[i], remove = 0, add = outdent ? 0 : TabSize;
                if (outdent)
                {
                    if (_lines[i].StartsWith("\t", StringComparison.Ordinal)) remove = 1;
                    else while (remove < TabSize && remove < _lines[i].Length && _lines[i][remove] == ' ') remove++;
                }
                result.Append(_text, previous, start - previous).Append(' ', add);
                previous = start + remove;
                cursor += Map(_cursor, start, remove, add);
                anchor += Map(_selectAnchor, start, remove, add);
            }
            result.Append(_text, previous, _text.Length - previous);
            ApplyEdit(result.ToString(), anchor, cursor);
        }

        public void InsertLineBreak()
        {
            if (Locked) return;
            EnsureLayout(0);
            int start = _lineStarts[IndexToLine(SelStart)];
            int end = start;
            while (end < SelStart && (_text[end] == ' ' || _text[end] == '\t')) end++;
            string prefix = _text.Substring(start, end - start);
            char left = SelStart > 0 ? _text[SelStart - 1] : '\0';
            char right = SelEnd < _text.Length ? _text[SelEnd] : '\0';
            string inner = "\n" + prefix + (left == '[' || left == '{' ? "    " : "");
            bool pair = !HasSelection && ((left == '[' && right == ']') || (left == '{' && right == '}'));
            int caret = SelStart + inner.Length;
            ApplyEdit(_text.Remove(SelStart, SelEnd - SelStart).Insert(SelStart,
                inner + (pair ? "\n" + prefix : "")), caret, caret);
        }

        public void Backspace(bool word = false)
        {
            if (Locked) return;
            if (HasSelection) { DeleteSelection(); return; }
            if (_cursor == 0) return;
            EnsureLayout(0);
            int column = IndexToColumn(_cursor);
            int count = word ? _cursor - WordBoundary(_cursor, -1) : 1;
            if (!word && column > 0 && string.IsNullOrWhiteSpace(_text.Substring(_cursor - column, column)))
            {
                int limit = (column - 1) % TabSize + 1;
                while (count < limit && _text[_cursor - count - 1] == ' ') count++;
            }
            DeleteRange(_cursor - count, count);
        }

        public void ApplyEdit(string text, int anchor, int cursor)
        {
            if (Locked || text == _text) return;
            RecordSnapshot();
            SetTextWithoutNotify(text);
            Select(anchor, cursor);
            NotifyChanged();
        }

        public bool FindPrevious(string search)
        {
            if (string.IsNullOrEmpty(search) || _text.Length == 0) return false;
            int match = SelStart == 0 ? -1 : _text.LastIndexOf(search, SelStart - 1, StringComparison.OrdinalIgnoreCase);
            if (match < 0) match = _text.LastIndexOf(search, StringComparison.OrdinalIgnoreCase);
            if (match < 0) return false;
            Select(match, match + search.Length);
            return true;
        }

        public bool FindNext(string search)
        {
            if (string.IsNullOrEmpty(search)) return false;
            int start = Mathf.Clamp(_cursor, 0, _text.Length);
            int match = _text.IndexOf(search, start, StringComparison.OrdinalIgnoreCase);
            if (match < 0 && start > 0)
                match = _text.IndexOf(search, 0, StringComparison.OrdinalIgnoreCase);
            if (match < 0) return false;
            _selectAnchor = match;
            _cursor = match + search.Length;
            EnsureLayout(0f);
            EnsureCursorVisible();
            return true;
        }

        public bool ReplaceNext(string search, string replacement)
        {
            if (ReadOnly || RuntimeReplayMode || string.IsNullOrEmpty(search)) return false;
            if (!HasSelection || !string.Equals(_text.Substring(SelStart, SelEnd - SelStart),
                    search, StringComparison.OrdinalIgnoreCase))
            {
                if (!FindNext(search)) return false;
            }
            ReplaceSelection(replacement ?? "");
            EnsureLayout(0f);
            FindNext(search);
            return true;
        }

        public int ReplaceAll(string search, string replacement)
        {
            if (ReadOnly || RuntimeReplayMode || string.IsNullOrEmpty(search)) return 0;
            var result = new StringBuilder();
            int cursor = 0;
            int count = 0;
            int match;
            while ((match = _text.IndexOf(search, cursor, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                result.Append(_text, cursor, match - cursor);
                result.Append(replacement ?? "");
                cursor = match + search.Length;
                count++;
            }
            if (count == 0) return 0;
            result.Append(_text, cursor, _text.Length - cursor);
            RecordSnapshot();
            _text = result.ToString();
            _cursor = _selectAnchor = Mathf.Min(_cursor, _text.Length);
            _layoutDirty = true;
            NotifyChanged();
            EnsureLayout(0f);
            EnsureCursorVisible();
            return count;
        }

        public void GoToLine(int lineNumber)
        {
            EnsureLayout(0f);
            int line = Mathf.Clamp(lineNumber - 1, 0, _lines.Count - 1);
            _cursor = _selectAnchor = _lineStarts[line];
            EnsureCursorVisible();
        }

        private int WordBoundary(int index, int direction)
        {
            if (direction < 0)
            {
                while (index > 0 && !IsWordChar(_text[index - 1])) index--;
                return FindWordStart(index);
            }
            while (index < _text.Length && !IsWordChar(_text[index])) index++;
            return FindWordEnd(index);
        }

        private void MoveHorizontal(int dir, bool shift, bool byWord)
        {
            int next;
            if (byWord) next = WordBoundary(_cursor, dir);
            else next = Mathf.Clamp(_cursor + dir, 0, _text.Length);

            if (!shift && HasSelection)
            {
                //  collapses selection to the edge
                next = dir < 0 ? SelStart : SelEnd;
                _selectAnchor = next;
            }
            else if (!shift) _selectAnchor = next;

            _cursor = next;
            _desiredColumn = -1;
        }

        /// <summary>
        /// 上下移动按逻辑行（2026-09-01 v3：移除自动换行后逻辑行=可视行）。
        /// </summary>
        private void MoveVertical(int dir, bool shift)
        {
            if (_lines.Count == 0) return;

            int line = IndexToLine(_cursor);
            int column = _cursor - _lineStarts[line];

            // 期望列：从长行移到短行再移回来时不丢列
            if (_desiredColumn >= 0) column = _desiredColumn;
            else _desiredColumn = column;

            int targetLine = Mathf.Clamp(line + dir, 0, _lines.Count - 1);
            int col = Mathf.Clamp(column, 0, _lines[targetLine].Length);
            int next = _lineStarts[targetLine] + col;

            if (!shift) _selectAnchor = next;
            _cursor = next;
        }

        /// <summary>Home / End：跳到当前逻辑行的行首 / 行尾。</summary>
        private void MoveToLineEdge(int dir, bool shift)
        {
            if (_lines.Count == 0) return;

            int line = IndexToLine(_cursor);
            int lineStartIdx = _lineStarts[line];

            int next = dir < 0
                ? lineStartIdx
                : lineStartIdx + _lines[line].Length;

            if (!shift) _selectAnchor = next;
            _cursor = next;
            _desiredColumn = -1;
        }

        // ---------------- 选区 ----------------

        public bool HasSelection => _cursor != _selectAnchor;
        public int SelStart => Mathf.Min(_cursor, _selectAnchor);
        public int SelEnd => Mathf.Max(_cursor, _selectAnchor);

        private void SelectAll()
        {
            _selectAnchor = 0;
            _cursor = _text.Length;
        }

        private void SelectWordAt(int index)
        {
            _selectAnchor = FindWordStart(index);
            _cursor = FindWordEnd(index);
        }

        private int FindWordStart(int index)
        {
            index = Mathf.Clamp(index, 0, _text.Length);
            while (index > 0 && IsWordChar(_text[index - 1])) index--;
            return index;
        }

        private int FindWordEnd(int index)
        {
            index = Mathf.Clamp(index, 0, _text.Length);
            while (index < _text.Length && IsWordChar(_text[index])) index++;
            return index;
        }

        private static bool IsWordChar(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_';
        }

        // ---------------- 编辑 ----------------

        public void ReplaceSelection(string insert, bool typing = false)
        {
            if (Locked) return;
            insert = Newlines(insert);
            int start = HasSelection ? SelStart : _cursor;
            int length = HasSelection ? SelEnd - start : 0;
            RecordSnapshot(typing);
            _text = _text.Remove(start, length).Insert(start, insert);
            _cursor = start + insert.Length;
            _selectAnchor = _cursor;
            _layoutDirty = true;
            NotifyChanged();
        }

        private void DeleteSelection()
        {
            if (!HasSelection) return;
            DeleteRange(SelStart, SelEnd - SelStart);
        }

        private void DeleteRange(int index, int length)
        {
            if (ReadOnly) return;
            index = Mathf.Clamp(index, 0, _text.Length);
            length = Mathf.Clamp(length, 0, _text.Length - index);
            if (length <= 0) return;

            RecordSnapshot();  // 2026-09-01：编辑前入栈
            _text = _text.Remove(index, length);
            _layoutDirty = true;
            _selectAnchor = _cursor = Mathf.Clamp(index, 0, _text.Length);
            NotifyChanged();
        }

        private void ClampCursor()
        {
            _cursor = Mathf.Clamp(_cursor, 0, _text.Length);
            _selectAnchor = Mathf.Clamp(_selectAnchor, 0, _text.Length);
        }

        private void NotifyChanged()
        {
            _desiredColumn = -1;
            EnsureLayout(0);
            EnsureCursorVisible();
            OnTextChanged?.Invoke(_text);
        }

        // ---------------- 剪贴板 ----------------

        private void DoCopy()
        {
            if (!HasSelection) return;
            EditorGUIUtility.systemCopyBuffer = _text.Substring(SelStart, SelEnd - SelStart);
        }

        private void DoPaste()
        {
            string paste = EditorGUIUtility.systemCopyBuffer;
            if (string.IsNullOrEmpty(paste)) return;
            if (paste.StartsWith("#VNChain ", StringComparison.Ordinal)) paste = paste.Substring(9);
            ReplaceSelection(paste);
        }

        // ---------------- 绘制 ----------------

        private void DrawBackground(Rect rect)
        {
            EditorGUI.DrawRect(rect, ColBg);
        }

        /// <summary>
        /// 2026-09-03：绘制出口段底色（合二为一后 @Confirm: 标记行及之后所有行）。
        ///
        /// <para><b>规则</b>：找到第一个整行 trim 后等于 <c>@Confirm:</c>（大小写
        /// 不敏感）的行，从该行起到底部加淡紫底色，做视觉分组。@Confirm: 标记
        /// 必须独占一行（与用户确认的分隔规则一致）。</para>
        /// </summary>
        private void DrawConfirmSectionBackground(Rect rect)
        {
            if (_lines.Count == 0) return;

            int confirmLine = FindConfirmLine();
            if (confirmLine < 0) return;

            float y0 = rect.y + PadTop + confirmLine * _lineHeight - _scroll.y;
            float y1 = rect.y + PadTop + _lines.Count * _lineHeight - _scroll.y;

            if (y1 < rect.y || y0 > rect.yMax) return;

            float drawY0 = Mathf.Max(y0, rect.y);
            float drawY1 = Mathf.Min(y1, rect.yMax);

            EditorGUI.DrawRect(
                new Rect(rect.x + GutterWidth, drawY0, rect.width - GutterWidth, drawY1 - drawY0),
                ColConfirmSectionBg);
        }

        /// <summary>找到 @Confirm: 标记行索引（整行 trim 后等于 @Confirm:，大小写不敏感）。无则返回 -1。</summary>
        private int FindConfirmLine() => _confirmIndex < 0 ? -1 : IndexToLine(_confirmIndex);
        private int _confirmIndex = -1;

        private void DrawGutter(Rect rect)
        {
            Rect gutter = new Rect(rect.x, rect.y, GutterWidth, rect.height);
            EditorGUI.DrawRect(gutter, ColGutterBg);
            EditorGUI.DrawRect(new Rect(gutter.xMax, rect.y, 1, rect.height),
                new Color(0.17f, 0.17f, 0.17f));

            // 2026-09-01 v3：移除自动换行后逻辑行=可视行，直接遍历 _lines
            int first = Mathf.Max(0, Mathf.FloorToInt(_scroll.y / _lineHeight) - 1);
            int last = Mathf.Min(_lines.Count - 1,
                first + Mathf.CeilToInt(rect.height / _lineHeight) + 2);

            for (int i = first; i <= last; i++)
            {
                float y = rect.y + PadTop + i * _lineHeight - _scroll.y;
                var r = new Rect(rect.x, y, GutterWidth - 6, _lineHeight);
                if (ErrorOffset >= 0 && IndexToLine(ErrorOffset) == i)
                    EditorGUI.DrawRect(new Rect(rect.x + 2, y, 3, _lineHeight), new Color(1f, .35f, .32f));
                GUI.Label(r, (i + 1).ToString(), _gutterStyle);
            }
        }

        private void DrawCurrentLine(Rect rect)
        {
            if (!_hasFocus) return;
            int line = IndexToLine(_cursor);
            float y = rect.y + PadTop + line * _lineHeight - _scroll.y;
            if (y < rect.y - _lineHeight || y > rect.yMax) return;

            EditorGUI.DrawRect(
                new Rect(rect.x + GutterWidth, y, rect.width - GutterWidth, _lineHeight),
                ColCurrentLine);
        }

        private void DrawSelection(Rect rect)
        {
            if (!HasSelection) return;

            if (_lines.Count == 0) return;

            int selStart = SelStart, selEnd = SelEnd;

            // 只遍历选区覆盖的逻辑行区间，避免全量扫描
            int startLine = IndexToLine(selStart);
            int endLine = IndexToLine(selEnd);

            startLine = Math.Max(startLine, (int)(_scroll.y / _lineHeight) - 1);
            endLine = Math.Min(endLine, startLine + PageSize + 4);
            for (int line = startLine; line <= endLine; line++)
            {
                string lineStr = _lines[line];
                int lineStartIdx = _lineStarts[line];

                int a = Mathf.Max(selStart, lineStartIdx);
                int b = Mathf.Min(selEnd, lineStartIdx + lineStr.Length);
                if (b <= a) continue;

                EnsureLineAdvance(lineStr);

                // 2026-09-01 v2：按 GUIStyle.CalcSize 实测的字符 advance 算选区起止 X
                int aIdx = Mathf.Clamp(a - lineStartIdx, 0, lineStr.Length);
                int bIdx = Mathf.Clamp(b - lineStartIdx, 0, lineStr.Length);
                float x0 = rect.x + GutterWidth + PadLeft + _lineAdvanceX[aIdx] - _scroll.x;
                float x1 = rect.x + GutterWidth + PadLeft + _lineAdvanceX[bIdx] - _scroll.x;
                float y = rect.y + PadTop + line * _lineHeight - _scroll.y;

                if (y + _lineHeight < rect.y || y > rect.yMax) continue;

                EditorGUI.DrawRect(new Rect(x0, y, Mathf.Max(x1 - x0, 1f), _lineHeight),
                    ColSelection);
            }
        }

        /// <summary>R10：运行时命令高亮（三态背景条，绘制在选区之下、文字之上）。</summary>
        private void DrawRuntimeHighlights(Rect rect)
        {
            if (_runtimeSpans.Count == 0) return;

            foreach (var span in _runtimeSpans)
            {
                int line = IndexToLine(span.Start);
                string lineStr = _lines[line];
                EnsureLineAdvance(lineStr);

                int aIdx = Mathf.Clamp(span.Start - _lineStarts[line], 0, lineStr.Length);
                int bIdx = Mathf.Clamp(aIdx + span.Length, 0, lineStr.Length);
                if (bIdx <= aIdx) continue;

                float x0 = rect.x + GutterWidth + PadLeft + _lineAdvanceX[aIdx] - _scroll.x;
                float x1 = rect.x + GutterWidth + PadLeft + _lineAdvanceX[bIdx] - _scroll.x;
                float y = rect.y + PadTop + line * _lineHeight - _scroll.y;

                if (y + _lineHeight < rect.y || y > rect.yMax) continue;

                Color c;
                switch (span.State)
                {
                    case RuntimeNodeState.Running: c = ColRunning; break;
                    case RuntimeNodeState.Pointer: c = ColPointer; break;
                    default: c = ColExecuted; break;
                }
                EditorGUI.DrawRect(new Rect(x0, y, Mathf.Max(x1 - x0, 1f), _lineHeight), c);
            }
        }

        private void DrawTokens(Rect rect)
        {
            if (_lines.Count == 0) return;

            int first = Mathf.Max(0, Mathf.FloorToInt(_scroll.y / _lineHeight) - 1);
            int last = Mathf.Min(_lines.Count - 1,
                first + Mathf.CeilToInt(rect.height / _lineHeight) + 2);

            // 裁剪：只绘制 gutter 右侧区域，防止文字溢出到行号栏
            GUI.BeginGroup(new Rect(rect.x + GutterWidth, rect.y,
                rect.width - GutterWidth, rect.height));

            for (int line = first; line <= last; line++)
            {
                string lineStr = _lines[line];
                float y = PadTop + line * _lineHeight - _scroll.y;
                bool isSelectedLine = LineMatchesSelection(line);
                int activeStart = SelectedOffset - _lineStarts[line], activeEnd = activeStart;
                if (isSelectedLine)
                    foreach (var span in ScanCommandSpans(lineStr))
                        if (span.NameStart == activeStart) activeEnd = span.ArgEnd;

                EnsureLineAdvance(lineStr);

                float cursorX = PadLeft - _scroll.x;
                foreach (var token in _lineTokens[line])
                {
                    int a = token.Column;
                    int b = token.Column + token.Length;
                    if (b <= a) continue;

                    string slice = token.Text;
                    // 2026-09-01 v2：用 GUIStyle.CalcSize 实测 token 宽度（与 GUI.Label
                    // 实际渲染完全一致）—— 解决 token 间空档问题
                    float sliceW = _lineAdvanceX[b] - _lineAdvanceX[a];

                    // 裁剪
                    if (cursorX + sliceW > -200f && cursorX < rect.width + 200f)
                    {
                        Color c = isSelectedLine && a >= activeStart && a <= activeEnd ? ColHighlight : token.Color;
                        // 2026-09-03：宽度 +1f 容纳 CalcSize 与 GUI.Label 实际渲染的 1px 偏差，
                        //   防止等宽字体最后一个字符被 TextClipping.Clip 裁掉
                        var r = new Rect(cursorX, y, sliceW + 1f, _lineHeight);

                        var old = _textStyle.normal.textColor;
                        _textStyle.normal.textColor = c;
                        GUI.Label(r, slice, _textStyle);
                        _textStyle.normal.textColor = old;
                    }
                    cursorX += sliceW;
                }
            }

            GUI.EndGroup();
        }

        private void DrawCursor(Rect rect)
        {
            if (_lines.Count == 0) return;

            int line = IndexToLine(_cursor);
            string lineStr = _lines[line];

            EnsureLineAdvance(lineStr);

            // 2026-09-01 v2：按 GUIStyle.CalcSize 实测的字符 advance 算光标 X
            int col = Mathf.Clamp(_cursor - _lineStarts[line], 0, lineStr.Length);
            float cursorAdvance = _lineAdvanceX[col];

            float x = rect.x + GutterWidth + PadLeft + cursorAdvance - _scroll.x;
            float y = rect.y + PadTop + line * _lineHeight - _scroll.y;

            if (y < rect.y - _lineHeight || y > rect.yMax) return;
            if (x < rect.x + GutterWidth - 1f || x > rect.xMax + 1f) return;
            if (!Locked)
            {
                Input.compositionCursorPos = GUIUtility.GUIToScreenPoint(new Vector2(x, y + _lineHeight));
                if (!string.IsNullOrEmpty(Input.compositionString))
                {
                    var area = new Rect(x, y, Mathf.Max(0, rect.xMax - x), _lineHeight);
                    EditorGUI.DrawRect(area, ColBg);
                    GUI.Label(area, Input.compositionString, _textStyle);
                }
            }

            EditorGUI.DrawRect(new Rect(x, y, 2f, _lineHeight), ColCursor);
        }

        /// <summary>该行是否为画布选中节点对应的命令行。</summary>
        private bool LineMatchesSelection(int line) =>
            SelectedOffset >= 0 && IndexToLine(SelectedOffset) == line;

        private void EnsureCursorVisible()
        {
            if (_lines.Count == 0 || _viewportWidth <= 0f) return;
            int line = IndexToLine(_cursor);
            string text = _lines[line];
            EnsureLineAdvance(text);
            int column = Mathf.Clamp(_cursor - _lineStarts[line], 0, text.Length);
            float x = _lineAdvanceX[column];
            float y = PadTop + line * _lineHeight;
            if (x < _scroll.x) _scroll.x = x;
            else if (x + 12f > _scroll.x + _viewportWidth)
                _scroll.x = x + 12f - _viewportWidth;
            if (y < _scroll.y) _scroll.y = y;
            else if (y + _lineHeight > _scroll.y + _viewportHeight)
                _scroll.y = y + _lineHeight - _viewportHeight;
            _scroll.x = Mathf.Max(0f, _scroll.x);
            _scroll.y = Mathf.Max(0f, _scroll.y);
        }

        private void DrawScrollbars(ref Rect rect)
        {
            MeasureWidth();
            const float bar = 13f;
            bool vertical = ContentHeight > rect.height;
            float width = _maxWidth + PadLeft * 2 + 12;
            bool horizontal = width > rect.width - GutterWidth - (vertical ? bar : 0);
            if (horizontal) rect.height -= bar;
            if (ContentHeight > rect.height)
            {
                rect.width -= bar;
                _scroll.y = GUI.VerticalScrollbar(new Rect(rect.xMax, rect.y, bar, rect.height),
                    _scroll.y, rect.height, 0, ContentHeight);
            }
            else _scroll.y = 0;
            if (horizontal)
                _scroll.x = GUI.HorizontalScrollbar(new Rect(rect.x + GutterWidth, rect.yMax, rect.width - GutterWidth, bar),
                    _scroll.x, rect.width - GutterWidth, 0, width);
            else _scroll.x = 0;
        }

        private void MeasureWidth()
        {
            if (_maxWidth < 0)
            {
                _maxWidth = 0;
                foreach (string line in _lines)
                    _maxWidth = Mathf.Max(_maxWidth, _textStyle.CalcSize(new GUIContent(line)).x);
            }
        }

        public void Scroll(Vector2 delta)
        {
            _scroll += delta;
            EnsureLayout(0f);
            MeasureWidth();
            _scroll.x = Mathf.Clamp(_scroll.x, 0f, Mathf.Max(0f, _maxWidth - _viewportWidth + PadLeft));
            _scroll.y = Mathf.Clamp(_scroll.y, 0f,
                Mathf.Max(0f, ContentHeight - _viewportHeight));
        }

        public float ContentHeight => _lines.Count * _lineHeight + PadTop * 2;

        // ---------------- 词法分析 ----------------

        private struct Token
        {
            public string Text;
            public int Column;   // 行内起始列
            public int Length;
            public Color Color;
        }

        /// <summary>
        /// 行内词法着色。字符级扫描（不依赖 AST 解析）——
        /// 用户键入半成品（语法不完整）时也能正确着色，不会因解析失败而整行失效。
        /// </summary>
        private static List<Token> Tokenize(string line, int lineStartIndex)
        {
            var tokens = new List<Token>();
            if (string.IsNullOrEmpty(line)) return tokens;

            // 2026-09-03：@Confirm: 标记行整行用橙色着色（合二为一后进入段/出口段分隔标记）
            // 规则：整行 trim 后等于 @Confirm:（大小写不敏感，与 ScriptParser 一致）
            if (line.Trim().Equals("@Confirm:", StringComparison.OrdinalIgnoreCase))
            {
                tokens.Add(new Token
                {
                    Text = line,
                    Column = 0, Length = line.Length, Color = ColHighlight
                });
                return tokens;
            }

            int i = 0;
            while (i < line.Length)
            {
                char c = line[i];

                // 空白（连续空白合成一个 token，减少绘制调用）
                if (c == ' ' || c == '\t')
                {
                    int start = i;
                    while (i < line.Length && (line[i] == ' ' || line[i] == '\t')) i++;
                    tokens.Add(new Token
                    {
                        Text = line.Substring(start, i - start),
                        Column = start, Length = i - start, Color = ColPlain
                    });
                    continue;
                }

                // 字符串
                if (c == '"')
                {
                    int start = i;
                    i++;
                    while (i < line.Length && line[i] != '"')
                    {
                        if (line[i] == '\\' && i + 1 < line.Length) i++;
                        i++;
                    }
                    if (i < line.Length) i++;  // 闭合引号
                    tokens.Add(new Token
                    {
                        Text = line.Substring(start, i - start),
                        Column = start, Length = i - start, Color = ColString
                    });
                    continue;
                }

                // 标识符 / 命令名
                if (char.IsLetter(c) || c == '_')
                {
                    int start = i;
                    while (i < line.Length &&
                           (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;

                    // 后面紧跟 '(' → 命令名；否则是参数值
                    int j = i;
                    while (j < line.Length && line[j] == ' ') j++;
                    bool isCommand = j < line.Length && line[j] == '(';

                    tokens.Add(new Token
                    {
                        Text = line.Substring(start, i - start),
                        Column = start, Length = i - start,
                        Color = isCommand ? ColCommand : ColPlain
                    });
                    continue;
                }

                // 数字（含负号、小数）
                if (char.IsDigit(c) ||
                    (c == '-' && i + 1 < line.Length && char.IsDigit(line[i + 1])))
                {
                    int start = i;
                    if (c == '-') i++;
                    while (i < line.Length &&
                           (char.IsDigit(line[i]) || line[i] == '.')) i++;
                    tokens.Add(new Token
                    {
                        Text = line.Substring(start, i - start),
                        Column = start, Length = i - start, Color = ColNumber
                    });
                    continue;
                }

                // 操作符（& / -> 等，2026-09-03 强化：-> 整体识别为 Length=2 token，
                // 避免拆成 - 与 > 两个 token 后分别绘制时字符间出现 1px 缝隙）
                if (c == '&' || c == '|')
                {
                    tokens.Add(new Token
                    {
                        Text = c.ToString(), Column = i, Length = 1, Color = ColOperator
                    });
                    i++;
                    continue;
                }
                if (c == '-' && i + 1 < line.Length && line[i + 1] == '>')
                {
                    tokens.Add(new Token
                    {
                        Text = "->", Column = i, Length = 2, Color = ColOperator
                    });
                    i += 2;
                    continue;
                }
                if (c == '-' || c == '>')
                {
                    // 防御：孤立的 - / > 不会出现在合法语法里，但用户编辑中若出现仍染色
                    tokens.Add(new Token
                    {
                        Text = c.ToString(), Column = i, Length = 1, Color = ColOperator
                    });
                    i++;
                    continue;
                }

                // 括号 / 逗号 / 冒号 / @
                if (c == '(' || c == ')' || c == '[' || c == ']' ||
                    c == ',' || c == ':' || c == '@')
                {
                    tokens.Add(new Token
                    {
                        Text = c.ToString(), Column = i, Length = 1, Color = ColPunct
                    });
                    i++;
                    continue;
                }

                // 其他
                tokens.Add(new Token
                {
                    Text = c.ToString(), Column = i, Length = 1, Color = ColPlain
                });
                i++;
            }

            return tokens;
        }

        // 2026-09-01 v3：VisualRow / RebuildRows / FindWrapLength / IndexToRow 全部移除
        // 编辑器按 _text 中的 '\n' 显式切行（与 _lines 一一对应），不再做宽度折行。
        // 行结构由 ChainSerializer.SerializeFormatted 提供（含换行 + 4 空格缩进）。
    }
}
