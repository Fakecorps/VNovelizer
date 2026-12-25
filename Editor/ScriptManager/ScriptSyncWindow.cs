using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Conflict = ExcelToCsvConverter.Conflict;

/// <summary>Read-only until every divergent row has an explicit decision.</summary>
internal sealed class ScriptSyncWindow : EditorWindow
{
    private readonly List<Conflict> _items = new List<Conflict>();
    private readonly Dictionary<string,string> _selected = new Dictionary<string,string>();
    [SerializeField] private string _book, _target;
    private string _status;
    private Vector2 _scroll;

    internal static void Open(string book, string target)
    {
        var win = GetWindow<ScriptSyncWindow>("核对剧本");
        win.minSize = new Vector2(420, 300);
        win._book = book;
        win._target = target;
        win.Read();
        win.Show();
    }

    private void Read()
    {
        _items.Clear();
        _selected.Clear();
        _scroll = Vector2.zero;
        try
        {
            ExcelToCsvConverter.ConvertChecked(_book, _target, conflict =>
            {
                _items.Add(conflict);
                return conflict.Excel;
            }, true);
            _status = _items.Count == 0 ? "未发现双向冲突。可安全合并单侧修改。" :
                $"有 {_items.Count} 行需要选择。关闭此窗口不会写入。";
        }
        catch (Exception e) { _items.Clear(); _status = e.Message; _canApply = false; return; }
        _canApply = true;
    }

    private bool _canApply;

    private void OnGUI()
    {
        if (string.IsNullOrEmpty(_book)) { EditorGUILayout.HelpBox("请从剧本管理器选择核对。",MessageType.Info); return; }
        if (_status == null) Read();
        EditorGUILayout.LabelField(Path.GetFileName(_book), EditorStyles.boldLabel);
        EditorGUILayout.HelpBox(_status, _canApply ? MessageType.Info : MessageType.Warning);
        _scroll = EditorGUILayout.BeginScrollView(_scroll);
        foreach (var item in _items)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("行 " + item.Id, EditorStyles.boldLabel);
            DrawValue("同步基准", item.Baseline);
            DrawValue("Excel", item.Excel);
            DrawValue("CSV", item.Csv);
            _selected.TryGetValue(item.Id, out string chosen);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Toggle(chosen == item.Excel, "保留 Excel", "Button")) _selected[item.Id] = item.Excel;
            if (GUILayout.Toggle(chosen == item.Csv, "保留 CSV", "Button")) _selected[item.Id] = item.Csv;
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndVertical();
        }
        EditorGUILayout.EndScrollView();
        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("重新读取")) Read();
        using (new EditorGUI.DisabledScope(!_canApply || _selected.Count != _items.Count || EditorApplication.isPlayingOrWillChangePlaymode))
            if (GUILayout.Button("备份并同步")) Apply();
        EditorGUILayout.EndHorizontal();
    }

    private static void DrawValue(string label, string value)
    {
        EditorGUILayout.BeginHorizontal();
        EditorGUILayout.LabelField(label, GUILayout.Width(75));
        EditorGUILayout.LabelField(value == null ? "无基准" : value == "" ? "（空）" : value, EditorStyles.wordWrappedLabel);
        if (value != null && GUILayout.Button("复制", GUILayout.Width(44))) EditorGUIUtility.systemCopyBuffer = value;
        EditorGUILayout.EndHorizontal();
    }

    private void Apply()
    {
        try
        {
            ExcelToCsvConverter.ConvertChecked(_book, _target, current =>
            {
                var old = _items.Find(x => x.Id == current.Id);
                if (old == null || current.Excel != old.Excel || current.Csv != old.Csv || current.Baseline != old.Baseline)
                    throw new IOException("冲突内容已变化，请重新读取。");
                return _selected[current.Id];
            }, false);
            AutoExcelConverter.RefreshTimestampForFile(_book);
            AssetDatabase.Refresh();
            ScriptFiles.Notify(_book);
            _status = "已同步。原件备份保存在对应文件旁的 .bak~ 文件中。";
            _canApply = false;
            _items.Clear();
        }
        catch (Exception e) { _status = e.Message; _canApply = false; }
    }
}
