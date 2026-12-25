using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VNovelizer.Editor.RowPerformanceEditor;

/// <summary>Report potential hits in both sources. Dialogue is never rewritten automatically.</summary>
internal static class ScriptReferences
{
    internal static IEnumerable<string> Find(string id, params string[] exclude)
    {
        if (string.IsNullOrWhiteSpace(id)) yield break;
        var folder = VNProjectConfig.Instance?.GetExcelFolderPath();
        var sources = VNScriptCsvLocator.GetAllCsvPaths().Concat(
            Directory.Exists(folder) ? ScriptFiles.Books(folder) : Enumerable.Empty<string>());
        var ignored = new HashSet<string>(exclude.Select(Path.GetFullPath), ScriptFiles.Paths);
        foreach (string path in sources)
        {
            if (ignored.Contains(Path.GetFullPath(path))) continue;
            string result;
            try
            {
                IEnumerable<string[]> rows = Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase)
                    ? new RowScriptDocument(path).Rows
                    : new ExcelToCsvConverter.Book(path).Rows.Skip(1);
                var ids = rows.Where(row => row.Skip(1).Any(cell =>
                    cell != null && cell.IndexOf(id, StringComparison.OrdinalIgnoreCase) >= 0))
                    .Select(row => row[0]).ToArray();
                if (ids.Length == 0) continue;
                result = $"{path}  ·  {string.Join(", ", ids)}";
            }
            catch (Exception e) { result = $"无法检查 {path}  {e.Message}"; }
            yield return result;
        }
    }

    internal static bool Confirm(string action, string id, string note)
    {
        string[] matches;
        try { matches = Find(id).ToArray(); }
        catch (Exception e) { matches = new[] { "扫描未完成  " + e.Message }; }
        string report = string.Join("\n", matches);
        string text = $"{action}\n{note}\n不会替换剧本、译文或旧存档中的引用。仅检查本地表格中的文本匹配。\n\n";
        text += report.Length == 0 ? "未找到匹配行。" : report.Substring(0, Math.Min(650, report.Length));
        if (report.Length > 650) text += "\n…";
        int decision = EditorUtility.DisplayDialogComplex("检查引用 · " + id, text,
            "确认" + action, "取消", "复制清单并返回");
        if (decision == 2) EditorGUIUtility.systemCopyBuffer = action + "\n" + report;
        return decision == 0;
    }
}
