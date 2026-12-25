using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using VNovelizer.Core.Commands.Chain;
using VNovelizer.Core.Commands.Meta;

namespace VNovelizer.Editor.RowPerformanceEditor
{
    /// <summary>One draft and one commit per user edit. Only an explicit graph edit may replace the draft.</summary>
    public class TextChainEditor
    {
        public event Func<RowCommandText, bool> OnCommit;
        public event Action OnDraftChanged;
        public event Action<int, bool> OnCommandDoubleClicked;
        public event Action<bool, int> OnCommandSelected;
        private const string FontKey = "VNovelizer.RowPerfEditor.Font";
        private readonly VisualElement _root;
        private readonly VnCodeEditorIMGUI _editor = new VnCodeEditorIMGUI();
        // The first keyboard request can precede IMGUI's first layout pass.
        // The buffer always owns one keyboard control, even before that pass.
        private sealed class CodeContainer : IMGUIContainer
        {
            public CodeContainer(Action draw) : base(draw) { }
            public override bool canGrabFocus => focusable && enabledInHierarchy && visible &&
                resolvedStyle.display != DisplayStyle.None;
        }
        private readonly IMGUIContainer _code;
        private readonly VisualElement _searchBar, _jumpBar;
        private readonly TextField _search = new TextField(), _replacement = new TextField();
        private readonly IntegerField _line = new IntegerField();
        private readonly Label _position = new Label(), _info = new Label();
        private readonly List<Button> _editing = new List<Button>();
        private IVisualElementScheduledItem _debounce;
        private RowCommandText _parts = new RowCommandText("");
        private int _errorOffset = -1;
        private bool _valid = true;
        private bool _committing;
        public bool CanUndo => !_editor.Locked && _editor.CanUndo;
        public bool CanRedo => !_editor.Locked && _editor.CanRedo;
        public void EditHistory(bool redo)
        {
            if (_editor.Locked) return;
            if (redo) _editor.Redo(); else _editor.Undo();
            Flush();
            FocusCode();
        }
        public bool Pending => _debounce != null;
        public bool HasFocus => _code.panel?.focusController?.focusedElement == _code;
        public bool CanEditGraph => !Pending && _valid && !_committing;
        public string GetEntryText() => _parts.Entry;
        public string GetConfirmText() => _parts.Confirm;
        public string GetFullText() => _editor.Text;

        public TextChainEditor(VisualElement root)
        {
            _root = root;
            _root.AddToClassList("vn-textchain-panel");
            _editor.SetFontSize(EditorPrefs.GetInt(FontKey, 13));
            var tools = Row();
            var title = new Label("命令链");
            title.AddToClassList("vn-code-title");
            tools.Add(title);
            tools.Add(Space());
            Add(tools, "插入", "插入命令或控制符", InsertMenu, true);
            Add(tools, "格式化", "格式化完整命令链  Shift+Alt+F", Format, true);
            Add(tools, "查找", "查找与替换  Ctrl+F", Find);
            Add(tools, "⋯", "行号、字体和快捷键", Options);

            _searchBar = new VisualElement();
            root.Add(_searchBar);
            var find = Row(_searchBar);
            Field(find, _search, "查找");
            Add(find, "↑", "上一个  Shift+Enter", () => Match(true));
            Add(find, "↓", "下一个  Enter", () => Match(false));
            Add(find, "×", "关闭  Esc", CloseTools);
            var replace = Row(_searchBar);
            Field(replace, _replacement, "替换");
            Add(replace, "替换", "替换当前匹配", Replace, true);
            Add(replace, "全部", "全部替换，可一次撤销", () =>
            {
                int n = _editor.ReplaceAll(_search.value, _replacement.value);
                Message($"替换 {n} 处");
            }, true);
            _jumpBar = Row();
            Field(_jumpBar, _line, "行号");
            Add(_jumpBar, "跳转", "跳转到指定行", Jump);
            Add(_jumpBar, "×", "关闭  Esc", CloseTools);
            _jumpBar.style.display = _searchBar.style.display = DisplayStyle.None;
            _search.RegisterValueChangedCallback(_ => Message(""));
            _root.RegisterCallback<KeyDownEvent>(HandleKey, TrickleDown.TrickleDown);

            _code = new CodeContainer(Draw) { focusable = true, name = "vn-command-code" };
            _code.AddToClassList("vn-codefield-imgui");
            root.Add(_code);
            var bottom = Row();
            _info.AddToClassList("vn-code-message");
            _info.RegisterCallback<MouseDownEvent>(_ => RevealError());
            bottom.Add(_info);
            bottom.Add(Space());
            _position.AddToClassList("vn-code-position");
            _position.tooltip = "跳转到行  Ctrl+G";
            _position.RegisterCallback<MouseDownEvent>(_ => ShowJump());
            bottom.Add(_position);

            _editor.OnTextChanged += Changed;
            _editor.OnFindRequested += Find;
            _editor.OnGotoRequested += ShowJump;
            _editor.OnFormatRequested += Format;
            _editor.OnCompleteRequested += Complete;
            _editor.OnZoom += delta => ResizeFont(_editor.FontSize + delta);
            _editor.OnCommandDoubleClicked += (pos, confirm) => OnCommandDoubleClicked?.Invoke(pos, confirm);
            _editor.OnCommandPositionClicked += pos =>
            {
                if (!Flush()) return;
                bool confirm = _parts.MarkerOffset >= 0 && pos >= _parts.ConfirmOffset;
                OnCommandSelected?.Invoke(confirm, confirm ? pos - _parts.ConfirmOffset : pos);
            };
        }

        private VisualElement Row(VisualElement parent = null)
        {
            var row = new VisualElement();
            row.AddToClassList("vn-code-tools");
            (parent ?? _root).Add(row);
            return row;
        }

        private static VisualElement Space()
        {
            var space = new VisualElement();
            space.style.flexGrow = 1;
            return space;
        }

        private static void Field(VisualElement row, VisualElement field, string title)
        {
            row.Add(new Label(title));
            field.AddToClassList("vn-code-field");
            row.Add(field);
        }

        private void Add(VisualElement row, string label, string tooltip, Action action, bool edit = false)
        {
            var button = new Button(action) { text = label, tooltip = tooltip };
            row.Add(button);
            if (edit) _editing.Add(button);
        }

        private void Draw()
        {
            Rect rect = GUILayoutUtility.GetRect(GUIContent.none, GUIStyle.none,
                GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            _editor.OnGUI(rect);
            if (Event.current.type != EventType.Repaint) return;
            string position = $"行 {_editor.LineNumber}   列 {_editor.ColumnNumber}";
            if (_position.text != position) _position.text = position;
        }

        private void HandleKey(KeyDownEvent e)
        {
            bool enter = e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter;
            if (e.keyCode == KeyCode.Escape &&
                (_searchBar.style.display.value == DisplayStyle.Flex || _jumpBar.style.display.value == DisplayStyle.Flex))
                CloseTools();
            else if (enter && _searchBar.Contains(e.target as VisualElement))
            {
                if (e.target == _replacement || _replacement.Contains(e.target as VisualElement)) Replace();
                else Match(e.shiftKey);
            }
            else if (enter && (e.target == _line || _jumpBar.Contains(e.target as VisualElement))) Jump();
            else if (HasFocus || e.target == _code)
            {
                if (e.keyCode == KeyCode.Tab && !e.actionKey && !e.altKey && !_editor.Locked)
                    _editor.Indent(e.shiftKey);
                else if (e.actionKey && e.keyCode == KeyCode.F) Find();
                else if (e.actionKey && e.keyCode == KeyCode.G) ShowJump();
                else if (e.keyCode == KeyCode.F3) Match(e.shiftKey);
                else return;
            }
            else return;
            e.PreventDefault();
            e.StopImmediatePropagation();
            _code.MarkDirtyRepaint();
        }

        public void FocusCode()
        {
            _code.Focus();
            _editor.RequestFocus();
            _code.MarkDirtyRepaint();
        }

        private void Find()
        {
            _jumpBar.style.display = DisplayStyle.None;
            _searchBar.style.display = DisplayStyle.Flex;
            if (_editor.HasSelection && !_editor.SelectedText.Contains("\n"))
                _search.value = _editor.SelectedText;
            _search.Focus();
            _search.SelectAll();
        }

        private void Match(bool previous)
        {
            bool ok = previous ? _editor.FindPrevious(_search.value) : _editor.FindNext(_search.value);
            Message(ok ? $"匹配在第 {_editor.LineNumber} 行" : "未找到");
        }

        private void Replace()
        {
            if (!_editor.Locked)
                Message(_editor.ReplaceNext(_search.value, _replacement.value) ? "已替换" : "未找到");
        }

        private void ShowJump()
        {
            _searchBar.style.display = DisplayStyle.None;
            _jumpBar.style.display = DisplayStyle.Flex;
            _line.value = _editor.LineNumber;
            _line.Focus();
            _line.SelectAll();
        }

        private void Jump()
        {
            _editor.GoToLine(_line.value);
            CloseTools();
        }

        private void CloseTools()
        {
            _searchBar.style.display = _jumpBar.style.display = DisplayStyle.None;
            Message("");
            FocusCode();
        }

        private void ResizeFont(int size)
        {
            _editor.SetFontSize(size);
            EditorPrefs.SetInt(FontKey, _editor.FontSize);
            _code.MarkDirtyRepaint();
        }

        private void Complete()
        {
            if (_editor.Locked) return;
            int end = _editor.Cursor, start = end;
            var source = _editor.Text;
            while (start > 0 && (char.IsLetterOrDigit(source[start - 1]) || source[start - 1] == '_')) start--;
            string prefix = source.Substring(start, end - start);
            if (prefix.Length == 0) { InsertMenu(); return; }
            var menu = new GenericMenu();
            int count = 0;
            foreach (var group in CommandMetaReader.GetGrouped())
                foreach (var command in group.Value)
                {
                    string name = command.Name;
                    if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    count++;
                    menu.AddItem(new GUIContent(name, command.Description ?? ""), false, () =>
                    {
                        if (_editor.Text != source || _editor.Locked) return;
                        bool hasArgs = end < source.Length && (source[end] == '(' || source[end] == '{');
                        _editor.Select(start, end);
                        _editor.ReplaceSelection(name + (hasArgs ? "" : "()"));
                        int cursor = start + name.Length + 1;
                        _editor.Select(cursor, cursor);
                        FocusCode();
                    });
                }
            if (count == 0) Message("没有匹配命令");
            else menu.ShowAsContext();
        }

        private void Options()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("跳转到行   Ctrl+G"), false, ShowJump);
            foreach (int size in new[] { 11, 12, 13, 14, 16, 18, 20 })
                menu.AddItem(new GUIContent("字号/" + size), _editor.FontSize == size, () => ResizeFont(size));
            menu.AddItem(new GUIContent("快捷键与语法"), false, () =>
                EditorUtility.DisplayDialog("命令链编辑",
                    "Tab / Shift+Tab    缩进 / 减少缩进（四空格）\nEnter    延续缩进\n" +
                    "Ctrl+J    补全命令    Ctrl+D    复制行或选区\nAlt+↑↓    移动行    Ctrl+滚轮    字号\n" +
                    "Ctrl+F    查找替换    F3 / Shift+F3    下一个 / 上一个\nCtrl+G    跳转到行\n" +
                    "Shift+Alt+F    格式化    Ctrl+S    保存\n点击行号选中整行，点击命令定位节点。\n\n" +
                    "-> 串行    & 并行    [] 分组\n@Confirm: 后的命令在确认时执行。", "关闭"));
            menu.ShowAsContext();
        }

        private void InsertMenu()
        {
            if (_editor.Locked) return;
            var menu = new GenericMenu();
            void Insert(string text, int back = 0)
            {
                _editor.ReplaceSelection(text);
                int cursor = _editor.Cursor - back;
                _editor.Select(cursor, cursor);
                FocusCode();
            }
            menu.AddItem(new GUIContent("串行   ->"), false, () => Insert(" -> "));
            menu.AddItem(new GUIContent("并行   &"), false, () => Insert(" & "));
            menu.AddItem(new GUIContent("分组   []"), false, () => Insert("[" + _editor.SelectedText + "]", 1));
            if (_parts.MarkerOffset < 0)
                menu.AddItem(new GUIContent("确认后推进"), false, () => AppendNextLine());
            menu.AddSeparator("");
            foreach (var pair in CommandMetaReader.GetGrouped())
                foreach (var command in pair.Value)
                {
                    string name = command.Name;
                    menu.AddItem(new GUIContent(pair.Key + "/" + name, command.Description ?? ""), false,
                        () => Insert(name + "()", 1));
                }
            menu.ShowAsContext();
        }

        public void AppendNextLine()
        {
            if (_editor.Locked || !Flush()) return;
            string next = _editor.Text.TrimEnd();
            if (_parts.MarkerOffset < 0) next += (next.Length > 0 ? "\n" : "") + "@Confirm:\n";
            else next += _parts.Confirm.Length > 0 ? " -> " : "\n";
            next += "nextline()";
            _editor.ApplyEdit(next, next.Length, next.Length);
            Flush();
        }

        private void Format()
        {
            if (_editor.Locked || !Flush()) { RevealError(); return; }
            if (!_parts.TryParse(out var a, out var b, out _, out _)) return;
            string text = RowCommandText.Display(
                a.Root == null ? "" : ChainSerializer.SerializeFormatted(a.Root),
                b.Root == null ? "" : ChainSerializer.SerializeFormatted(b.Root));
            int cursor = Math.Min(text.Length, _editor.Cursor);
            _editor.ApplyEdit(text, cursor, cursor);
            FocusCode();
        }

        public void SetTexts(string entry, string confirm, bool force = false)
        {
            if (!force && !CanEditGraph) return;
            CancelPending();
            _editor.SelectedOffset = -1;
            _editor.SetTextWithoutNotify(RowCommandText.Display(entry ?? _parts.Entry, confirm ?? _parts.Confirm));
            _editor.ResetHistory();
            if (force) _editor.Select(0, 0);
            _parts = new RowCommandText(_editor.Text);
            _valid = true;
            SetError(null, -1);
        }

        public void RestoreDraft(string text)
        {
            _editor.SetTextWithoutNotify(text);
            _editor.ResetHistory();
            Changed(_editor.Text);
        }

        private void Changed(string text)
        {
            _parts = new RowCommandText(text);
            CancelPending();
            _debounce = _root.schedule.Execute(() => Flush()).StartingIn(180);
            _editor.SelectedOffset = -1;
            _errorOffset = -1;
            Message("正在编辑");
            OnDraftChanged?.Invoke();
        }

        public bool Flush()
        {
            if (_debounce == null || _committing) return _valid;
            CancelPending();
            _committing = true;
            try { _valid = OnCommit?.Invoke(_parts) ?? true; }
            finally { _committing = false; }
            if (_valid) SetError(null, -1);
            return _valid;
        }

        public void CancelPending()
        {
            _debounce?.Pause();
            _debounce = null;
        }

        private void Message(string text)
        {
            if (_errorOffset < 0) _info.text = text;
            _code.MarkDirtyRepaint();
        }

        public void SetError(string error, int offset)
        {
            _valid = error == null;
            _errorOffset = _valid ? -1 : Math.Max(0, Math.Min(offset, _editor.Text.Length));
            _editor.ErrorOffset = _errorOffset;
            _info.EnableInClassList("vn-code-error", !_valid);
            _info.text = _valid ? (_editor.RuntimeReplayMode ? "试玩 · 只读" : "Tab  缩进") : "定位错误";
            _info.tooltip = error ?? "Shift+Tab  减少缩进";
            _code.MarkDirtyRepaint();
        }

        public void RevealError()
        {
            if (_errorOffset < 0) return;
            _editor.Select(_errorOffset, _errorOffset);
            FocusCode();
        }

        public void SetSelectedOffset(bool confirm, int offset)
        {
            _editor.SelectedOffset = offset < 0 ? -1 : offset + (confirm ? _parts.ConfirmOffset : 0);
            if (_editor.SelectedOffset >= 0 && !HasFocus)
                _editor.Select(_editor.SelectedOffset, _editor.SelectedOffset);
            _code.MarkDirtyRepaint();
        }

        public void SetRuntimeSourceTexts(string entrySource, string confirmSource)
        {
            var positions = new Dictionary<int, int>();
            MapCommandPositions(_parts.Entry, entrySource, 0, positions);
            MapCommandPositions(_parts.Confirm, confirmSource, _parts.ConfirmOffset, positions);
            _editor.SetRuntimePositionMap(positions);
        }

        private static void MapCommandPositions(string display, string source, int displayOffset,
            Dictionary<int, int> positions)
        {
            var formatted = ChainLexer.Tokenize(display ?? "");
            var original = ChainLexer.Tokenize(source ?? "");
            if (formatted.Count != original.Count) return;
            var segmentPositions = new Dictionary<int, int>();
            for (int i = 0; i < formatted.Count; i++)
            {
                if (formatted[i].Type != original[i].Type) return;
                if (formatted[i].Type != ChainTokenType.Command) continue;
                string a = formatted[i].Text;
                string b = original[i].Text;
                int aEnd = a.IndexOfAny(new[] { '(', '{' });
                int bEnd = b.IndexOfAny(new[] { '(', '{' });
                if (aEnd < 0 || bEnd < 0 ||
                    !string.Equals(a.Substring(0, aEnd).Trim(), b.Substring(0, bEnd).Trim(),
                        StringComparison.OrdinalIgnoreCase)) return;
                segmentPositions[displayOffset + formatted[i].Position] = original[i].Position;
            }
            foreach (var pair in segmentPositions) positions[pair.Key] = pair.Value;
        }

        /// <summary>R10：注入运行时命令高亮（state 为 null 时清空）。</summary>
        public void SetRuntimeHighlights(VNovelizer.Core.Diagnostics.LineNodeState state)
        {
            _editor?.SetRuntimeHighlights(state);
        }

        /// <summary>R10：切换运行时重播模式（双击命令 = 重播；键盘只读）。</summary>
        public void SetRuntimeReplayMode(bool replayMode)
        {
            if (_editor.RuntimeReplayMode == replayMode) return;
            _editor.RuntimeReplayMode = replayMode;
            foreach (var button in _editing) button.SetEnabled(!replayMode);
            if (_valid) SetError(null, -1);
        }
    }
}
