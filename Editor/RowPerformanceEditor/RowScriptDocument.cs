using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace VNovelizer.Editor.RowPerformanceEditor
{
    /// <summary>Validated snapshot of one CSV. Reopen before writing to retain unrelated disk edits.</summary>
    public sealed class RowScriptDocument
    {
        private readonly string _path;
        private readonly byte[] _original;
        private readonly bool _bom;
        private readonly string[] _records;
        private readonly List<string> _breaks = new List<string>();
        private readonly Dictionary<string, int> _indices = new Dictionary<string, int>(StringComparer.Ordinal);
        public readonly List<string[]> Rows = new List<string[]>();
        public string Header => _records[0];
        public int CommandIndex { get; }

        public RowScriptDocument(string path)
        {
            _path = path;
            _original = File.ReadAllBytes(path);
            _bom = _original.Length >= 3 && _original[0] == 239 && _original[1] == 187 && _original[2] == 191;
            int offset = _bom ? 3 : 0;
            string content = new UTF8Encoding(false, true).GetString(_original, offset, _original.Length - offset);
            _records = ScriptParser.SplitCSVRecords(content, out bool complete, _breaks);
            if (!complete) throw new InvalidDataException("CSV 含未闭合的双引号。");
            if (_records.Length == 0) throw new InvalidDataException("CSV 为空。");
            var header = ScriptParser.SplitCSV(Header);
            CommandIndex = ScriptParser.CommandColumn(header);
            for (int i = 1; i < _records.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(_records[i])) continue;
                var cells = ScriptParser.SplitCSV(_records[i]);
                if (cells.Length != header.Length)
                    throw new InvalidDataException($"CSV 第 {i + 1} 条记录有 {cells.Length} 列，表头为 {header.Length} 列。");
                if (ScriptParser.IsBlankRow(cells)) continue;
                string id = cells[0].Trim();
                if (id.Length == 0) throw new InvalidDataException($"CSV 第 {i+1} 条记录缺少 ID。");
                if (id.Length != 0)
                {
                    if (_indices.ContainsKey(id)) throw new InvalidDataException($"CSV 行 ID {id} 重复。");
                    _indices.Add(id, i);
                }
                Rows.Add(cells);
            }
        }

        public string GetCommand(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || !_indices.TryGetValue(id.Trim(), out int index))
                throw new InvalidDataException("无法定位唯一行，请核对行 ID。");
            return ScriptParser.SplitCSV(_records[index])[CommandIndex];
        }

        public bool ReplaceCommand(string expectedHeader, string id, string expected, string command)
        {
            if (!string.Equals(Header, expectedHeader, StringComparison.Ordinal))
                throw new InvalidDataException("CSV 表头已变化，草稿已保留。请重新加载后比较。");
            string disk = GetCommand(id);
            if (disk != expected) throw new InvalidDataException("磁盘上的命令已变化，草稿已保留。请重新加载后比较。");
            if (disk == command) return false;
            int index = _indices[id.Trim()];
            var cells = ScriptParser.SplitCSV(_records[index]);
            cells[CommandIndex] = command ?? "";
            _records[index] = string.Join(",", cells.Select(Escape));
            return true;
        }

        private static string Escape(string value)
        {
            if (value.IndexOfAny(new[] { '"', ',', '\r', '\n' }) < 0) return value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        public bool SameVersion(RowScriptDocument other) =>
            other != null && _original.SequenceEqual(other._original);

        public void Commit(string backup = null)
        {
            var text = new StringBuilder();
            for (int i = 0; i < _records.Length; i++)
            {
                text.Append(_records[i]);
                if (i < _breaks.Count) text.Append(_breaks[i]);
            }
            string tmp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp~";
            try
            {
                File.WriteAllText(tmp, text.ToString(), new UTF8Encoding(_bom));
                if (!_original.SequenceEqual(File.ReadAllBytes(_path)))
                    throw new IOException("保存期间 CSV 已变更，请重新加载后比较。");
                File.Replace(tmp, _path, backup);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
    }
}
