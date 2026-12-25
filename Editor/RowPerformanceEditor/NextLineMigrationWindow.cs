using System;
using System.Collections.Generic;
using System.IO;
using VNovelizer.Core.Commands.Chain;
using UnityEditor;
using UnityEngine;

namespace VNovelizer.Editor.RowPerformanceEditor
{
    /// <summary>
    /// nextline 显式化迁移工具（2026-08-31）。
    ///
    /// <para>
    /// <b>背景</b>：「本行演出完毕 → 推进下一行」曾是引擎隐式行为。改为显式命令后，
    /// 出口段（<c>@Confirm:</c>）执行完毕<b>不再</b>自动推进 —— 必须由链尾的
    /// <c>nextline()</c> 声明。存量剧本的出口段都没有 nextline，需要批量补齐。
    /// </para>
    ///
    /// <para>
    /// <b>只迁移出口段</b>：进入段不写 nextline 是合法的 ——「演出完毕等玩家点击」
    /// 正是视觉小说的标准交互，绝大多数行本就如此，不该被改写。
    /// </para>
    ///
    /// <para>
    /// <b>安全设计</b>：写回前自动备份为 <c>.csv.bak_yyyyMMdd_HHmmss</c>；
    /// 只改写 Command 列，其余单元格原样保留；按行 ID 匹配而非行序号。
    /// </para>
    /// </summary>
    public class NextLineMigrationWindow : EditorWindow
    {


        private class FileReport
        {
            public string Path;
            public List<string> Preview = new List<string>();  // 变更预览
            public RowScriptDocument Document;
            public readonly List<(string id, string old)> Changes = new List<(string, string)>();
            public int ChangedLines => Changes.Count;
            public bool Selected = true;
        }

        private readonly List<FileReport> _reports = new List<FileReport>();
        private Vector2 _scroll;
        private bool _scanned;

        // 开发期测试工具，默认不在菜单显示；需要时在 Scripting Define Symbols 加 VN_DEV_TOOLS
#if VN_DEV_TOOLS
        [MenuItem("VNovelizer/迁移与开发工具/nextline 迁移工具", false, 220)]
#endif
        public static void Open()
        {
            var win = GetWindow<NextLineMigrationWindow>("nextline 迁移");
            win.minSize = new Vector2(720, 460);
            win.Show();
        }

        private void OnGUI()
        {
            EditorGUILayout.Space(6);

            EditorGUILayout.HelpBox(
                "nextline 显式化后，出口段（@Confirm:）执行完毕不再自动推进下一行，" +
                "必须由链尾的 nextline() 声明。\n\n" +
                "本工具扫描工程内所有剧本 CSV，为「有出口段但缺 nextline」的行补上 nextline()。\n" +
                "进入段不处理——进入段等玩家点击是标准交互，不需要改写。\n" +
                "写回前会自动备份原文件。",
                MessageType.Info);

            EditorGUILayout.Space(8);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("扫描剧本", GUILayout.Height(26)))
                    Scan();

                GUI.enabled = _scanned && _reports.Count > 0;
                if (GUILayout.Button("应用迁移", GUILayout.Height(26)))
                    Apply();
                GUI.enabled = true;
            }

            EditorGUILayout.Space(8);

            if (!_scanned)
            {
                EditorGUILayout.LabelField("点击「扫描剧本」开始。");
                return;
            }

            if (_reports.Count == 0)
            {
                EditorGUILayout.HelpBox("没有可自动迁移的行。无效命令和流程分支需手动核对，请查看控制台。",
                    MessageType.Info);
                return;
            }

            _scroll = EditorGUILayout.BeginScrollView(_scroll);

            int total = 0;
            foreach (var report in _reports)
            {
                total += report.ChangedLines;

                using (new EditorGUILayout.VerticalScope("box"))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        report.Selected = EditorGUILayout.Toggle(report.Selected,
                            GUILayout.Width(18));
                        EditorGUILayout.LabelField(
                            Path.GetFileName(report.Path), EditorStyles.boldLabel);
                        EditorGUILayout.LabelField(
                            $"{report.ChangedLines} 行待迁移",
                            GUILayout.Width(110));
                    }

                    EditorGUI.indentLevel++;
                    int shown = 0;
                    foreach (string line in report.Preview)
                    {
                        if (shown++ >= 6)
                        {
                            EditorGUILayout.LabelField(
                                $"… 另有 {report.Preview.Count - 6} 行");
                            break;
                        }
                        EditorGUILayout.LabelField(line, EditorStyles.miniLabel);
                    }
                    EditorGUI.indentLevel--;
                }
            }

            EditorGUILayout.EndScrollView();

            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField($"合计 {total} 行待迁移（分布在 {_reports.Count} 个剧本）",
                EditorStyles.boldLabel);
        }

        // ---------------- 扫描 ----------------

        private void Scan()
        {
            _reports.Clear();
            _scanned = true;

            foreach (string path in FindScriptCsvPaths())
            {
                var report = Analyze(path);
                if (report != null && report.ChangedLines > 0)
                    _reports.Add(report);
            }

            Repaint();
        }

        /// <summary>【Fix-ScriptPicker】统一走 VNScriptCsvLocator：剧本输出目录顶层 CSV，
        /// 翻译表不再被当作剧本扫描迁移。</summary>
        private static List<string> FindScriptCsvPaths()
        {
            return VNScriptCsvLocator.GetAllCsvPaths();
        }

        /// <summary>
        /// 分析单个 CSV，返回待迁移报告（无需迁移则返回 null）。
        /// 预览阶段只读不写 —— 用户可以先看清楚再决定应用。
        /// </summary>
        private static FileReport Analyze(string path)
        {
            try
            {
                var doc = new RowScriptDocument(path);
                var report = new FileReport { Path = path, Document = doc };
                foreach (var cells in doc.Rows)
                {
                    string id = cells[0].Trim();
                    string original = cells[doc.CommandIndex];
                    if (id.Length == 0 || !TryAppendNextLine(original, out string updated)) continue;
                    doc.ReplaceCommand(doc.Header, id, original, updated);
                    report.Changes.Add((id, original));
                    if (report.Preview.Count < 64) report.Preview.Add($"行 {id}    {updated}");
                }
                return report;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"无法预览 {path}，{e.Message}");
                return null;
            }
        }

        public static bool TryAppendNextLine(string command, out string updated)
        {
            updated = command;
            var parts = new RowCommandText(command);
            if (string.IsNullOrWhiteSpace(parts.Confirm) ||
                !parts.TryParse(out _, out var exit, out _, out _) ||
                ChainParser.ContainsChoice(parts.Entry)) return false;
            var graph = AstToGraph.Convert(exit.Root);
            foreach (var node in graph.Nodes)
            {
                if (node.Kind == ChainGraphNodeKind.Choice ||
                    ChainParser.IsFlowCommand(node.CommandName) ||
                    string.Equals(node.CommandName, "nextline", StringComparison.OrdinalIgnoreCase)) return false;
            }
            updated = command.TrimEnd() + " -> nextline()";
            return new RowCommandText(updated).TryParse(out _, out _, out _, out _);
        }

        private void Apply()
        {
            int files = 0, rows = 0, skipped = 0;
            AutoExcelConverter.SuspendForSeconds(2);
            foreach (var report in _reports)
            {
                if (!report.Selected) continue;
                try
                {
                    if (!report.Document.SameVersion(new RowScriptDocument(report.Path)))
                        throw new IOException("预览后文件发生变化，请重新扫描。");
                    foreach (var change in report.Changes)
                        ExcelToCsvConverter.PrepareRowEdit(report.Path, change.id, change.old);
                    report.Document.Commit(report.Path + ".bak_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff"));
                    files++;
                    rows += report.ChangedLines;
                }
                catch (Exception e)
                {
                    skipped++;
                    Debug.LogWarning($"跳过迁移 {report.Path}，{e.Message}");
                }
            }
            AssetDatabase.Refresh();
            EditorUtility.DisplayDialog("迁移完成",
                $"已迁移 {files} 个剧本的 {rows} 行，跳过 {skipped} 个剧本。原文件已备份为 .csv.bak_时间戳。", "好");
            Scan();
        }
    }
}
