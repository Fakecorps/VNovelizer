using System;
using UnityEngine;
using UnityEditor;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using ExcelDataReader;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using VNovelizer.Editor.RowPerformanceEditor;

public class ExcelToCsvConverter : EditorWindow
{
    public static void ConvertAllExcelFiles() => TryConvertAllExcelFiles();

    internal static bool TryConvertAllExcelFiles()
    {
        // 注册编码提供程序（ExcelDataReader 需要）
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

        // 1. 获取全局配置
        VNProjectConfig config = VNProjectConfig.Instance;
        if (config == null)
        {
            Debug.LogError("无法加载 VNProjectConfig，请检查 Resources 文件夹。");
            return false;
        }

        // 2. 从配置中获取路径
        string excelFolderPath = config.GetExcelFolderPath();
        string csvOutputPath = config.GetCsvOutputPath();

        // 3. 路径校验
        if (string.IsNullOrEmpty(excelFolderPath) || string.IsNullOrEmpty(csvOutputPath))
        {
            Debug.LogError("路径配置未填写！请检查 Resources/VNProjectConfig 配置文件中的 ExcelSourceFolder 和 CsvOutputFolder。");
            return false;
        }

        Debug.Log($"来源路径: {excelFolderPath}");
        Debug.Log($"输出路径: {csvOutputPath}");

        if (!Directory.Exists(excelFolderPath))
        {
            Debug.LogError($"[错误] 找不到源文件夹: {excelFolderPath}");
            return false;
        }

        // 如果输出目录不存在，自动创建
        if (!Directory.Exists(csvOutputPath))
        {
            Directory.CreateDirectory(csvOutputPath);
        }

        // 4. 获取所有文件并遍历
        var files = ScriptFiles.Books(excelFolderPath);
        int updateCount = 0;
        int createCount = 0, failed = 0;

        foreach (string file in files)
        {
            string ext = Path.GetExtension(file).ToLower();
            string fileName = Path.GetFileName(file);

            // 过滤掉临时文件 (~$) 和非 Excel 文件
            if ((ext == ".xlsx" || ext == ".xls") && !fileName.StartsWith("~$"))
            {
                try
                {
                    bool isOverwritten = ConvertFile(file, csvOutputPath);

                    AutoExcelConverter.RefreshTimestampForFile(file);
                    ScriptFiles.Notify(file);
                    if (isOverwritten) updateCount++;
                    else createCount++;
                }
                catch (System.Exception e)
                {
                    failed++;
                    ScriptFiles.Notify(file, e.Message);
                    Debug.LogError($"文件 {fileName} 转换失败: {e.Message}\n{e.StackTrace}");
                }
            }
        }

        // 5. 刷新资源
        AssetDatabase.Refresh();

        // 6. 工作区新增/更新的 CSV 自动注册进 Addressables（未初始化 Addressables 的项目自动跳过）
        // 【修复】AssetDatabase.Refresh() 是异步的，立即调用 SyncWorkspace 时新 CSV 的 GUID 可能尚未就绪
        //         改用 delayCall 推迟到导入管线完成后执行，避免 "资产尚未导入，跳过" 导致漏注册
        EditorApplication.delayCall += VNAddressablesRegistrar.SyncWorkspace;

        Debug.Log($"转换结束。新建 {createCount}，更新 {updateCount}，失败 {failed}。");
        return failed == 0;
    }

    /// <summary>
    /// 转换单个文件
    /// </summary>
    /// <param name="filePath">Excel源文件绝对路径</param>
    /// <param name="targetFolder">CSV输出文件夹绝对路径</param>
    /// <returns>是否覆盖了旧文件</returns>
    internal sealed class Conflict : IOException
    {
        public readonly string Id, Excel, Csv, Baseline;
        public Conflict(string id, string excel, string csv, string baseline)
            : base($"行 {id} 的 Command 有冲突，已保留两个版本。请在剧本管理器中选择「核对」。")
        { Id = id; Excel = excel; Csv = csv; Baseline = baseline; }
    }

    internal sealed class Book
    {
        public readonly List<string[]> Rows = new List<string[]>();
        public readonly Dictionary<string, int> ById = new Dictionary<string, int>();
        public readonly int Command;
        public readonly byte[] Original;

        public Book(string path)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var bytes = new MemoryStream())
            {
                file.CopyTo(bytes);
                Original = bytes.ToArray();
            }
            using var stream = new MemoryStream(Original, false);
            using var reader = ExcelReaderFactory.CreateReader(stream);
            if (!reader.Read()) throw new InvalidDataException("工作簿没有表头。");
            int width = reader.FieldCount;
            while (width > 0 && string.IsNullOrWhiteSpace(reader.GetValue(width - 1)?.ToString())) width--;
            do
            {
                var row = new string[width];
                for (int i = 0; i < reader.FieldCount; i++)
                {
                    string cell = reader.GetValue(i)?.ToString() ?? "";
                    if (i < width) row[i] = cell;
                    else if (!string.IsNullOrWhiteSpace(cell))
                        throw new InvalidDataException($"Excel 第 {Rows.Count+1} 行在表头范围外有内容。");
                }
                if (Rows.Count == 0) Command = ScriptParser.CommandColumn(row);
                else if (!ScriptParser.IsBlankRow(row))
                {
                    string id = row[0].Trim();
                    if (id.Length == 0 || ById.ContainsKey(id))
                        throw new InvalidDataException($"Excel 第 {Rows.Count+1} 行 ID 为空或重复：{id}");
                    ById.Add(id, Rows.Count);
                }
                Rows.Add(row);
            } while (reader.Read());
        }

        public void CheckSheet(IXLWorksheet ws)
        {
            for (int i = 0; i < Rows[0].Length; i++)
                if (ws.Cell(1, i+1).GetString() != Rows[0][i])
                    throw new IOException("Excel 表头变化，请重新核对。");
        }

        public void Set(IXLWorksheet ws, string id, string value)
        {
            int index = ById[id];
            var cell = ws.Cell(index+1, Command+1);
            if (ws.Cell(index+1, 1).GetString().Trim() != id || cell.HasFormula ||
                cell.GetString() != Rows[index][Command])
                throw new IOException($"Excel 行 {id} 已变化或含公式，已停止写入。");
            cell.Value = value;
        }
    }

    internal static string MergeCommand(string id, string excel, string csv, string baseline)
    {
        if (csv == null || excel == csv || csv == baseline) return excel;
        if (baseline != null && excel == baseline) return csv;
        throw new Conflict(id, excel, csv, baseline);
    }

    public static bool ConvertFile(string filePath, string targetFolder)
        => ConvertChecked(filePath, targetFolder, null, false);

    // A preview never mutates files. Even after manual selection, rebuild from disk and
    // compare all three values so an out-of-date dialog cannot win a later edit.
    internal static bool ConvertChecked(string filePath, string targetFolder,
        Func<Conflict,string> resolve, bool preview)
    {
        string name = Path.GetFileNameWithoutExtension(filePath);
        string match = LocateExcelFile(filePath) ??
            FindUniqueWorkbook(Path.GetDirectoryName(Path.GetFullPath(filePath)), name);
        if (match != null && !string.Equals(Path.GetFullPath(filePath), match, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"同名工作簿冲突：{filePath} 和 {match}");
        var book = new Book(filePath);
        string csvPath = Path.Combine(targetFolder, name + ".csv");
        string sidecar = GetSidecarPath(csvPath);
        byte[] before = File.Exists(csvPath) ? File.ReadAllBytes(csvPath) : null;
        byte[] priorMap = File.Exists(sidecar) ? File.ReadAllBytes(sidecar) : null;
        var csv = before == null ? new Dictionary<string,string>() : LoadCommandColumnFromCsv(csvPath);
        var baseline = LoadCommandSnapshot(sidecar);
        var merged = new Dictionary<string,string>();
        var pending = new Dictionary<string,string>();
        foreach (var pair in book.ById)
        {
            string id = pair.Key;
            string original = book.Rows[pair.Value][book.Command];
            csv.TryGetValue(id, out string candidate);
            baseline.TryGetValue(id, out string common);
            string value;
            try { value = MergeCommand(id, original, candidate, common); }
            catch (Conflict conflict) when (resolve != null)
            {
                value = resolve(conflict);
                if (value != original && value != candidate) throw;
            }
            merged[id] = value;
            if (value != original) pending.Add(id, value);
        }
        foreach (var pair in csv)
            if (!book.ById.ContainsKey(pair.Key) &&
                (!baseline.TryGetValue(pair.Key, out var old) || old != pair.Value))
                throw new InvalidDataException($"Excel 已删除行 {pair.Key}，CSV 仍有未确认内容。请先恢复源表中的行或备份后手动核对。");
        if (preview) return before != null;

        var content = new StringBuilder();
        for (int i = 0; i < book.Rows.Count; i++)
        {
            var row = book.Rows[i];
            if (i != 0 && ScriptParser.IsBlankRow(row)) continue;
            for (int j = 0; j < row.Length; j++)
            {
                if (j > 0) content.Append(',');
                content.Append(EscapeCsvCell(i > 0 && j == book.Command ? merged[row[0].Trim()] : row[j]));
            }
            content.AppendLine();
        }
        Directory.CreateDirectory(targetFolder);
        RequireUnchanged(filePath, book.Original);
        RequireUnchanged(csvPath, before);
        RequireUnchanged(sidecar, priorMap);
        if (resolve != null)
        {
            string suffix = "." + Guid.NewGuid().ToString("N") + ".bak~";
            File.Copy(filePath, filePath + suffix);
            if (before != null) File.Copy(csvPath, csvPath + suffix);
            if (priorMap != null) File.Copy(sidecar, sidecar + suffix);
        }
        if (pending.Count != 0)
        {
            if (Path.GetExtension(filePath).Equals(".xls", StringComparison.OrdinalIgnoreCase))
                throw new IOException("旧版 .xls 有待回写的命令，请先另存为 .xlsx。原稿未改动。");
            if (!TrySaveWorkbook(filePath, book.Original, workbook =>
            {
                var ws = workbook.Worksheet(1);
                book.CheckSheet(ws);
                foreach (var item in pending) book.Set(ws, item.Key, item.Value);
                RequireUnchanged(csvPath, before);
                RequireUnchanged(sidecar, priorMap);
            })) throw new IOException("Excel 未回写，已保留 CSV 和同步基准。请关闭占用文件并检查表头后重试。");
        }
        RequireUnchanged(csvPath, before);
        RequireUnchanged(sidecar, priorMap);
        WriteAtomic(csvPath, content.ToString());
        SaveCommandSnapshot(sidecar, merged);
        VNovelizer.Editor.RowPerformanceEditor.RowPerfEditorWindow.AfterConversion(csvPath, resolve != null);
        return before != null;
    }

    private static void RequireUnchanged(string path, byte[] version)
    {
        if (version == null ? File.Exists(path) : !File.Exists(path) || !version.SequenceEqual(File.ReadAllBytes(path)))
            throw new IOException($"文件在处理期间已变化：{Path.GetFileName(path)}，请重新核对。");
    }

    private static Dictionary<string, string> LoadCommandColumnFromCsv(string csvPath)
    {
        var document = new RowScriptDocument(csvPath);
        var result = new Dictionary<string, string>();
        foreach (var row in document.Rows)
            if (row[0].Trim().Length > 0) result.Add(row[0].Trim(), row[document.CommandIndex]);
        return result;
    }

    /// <summary>
    /// 更新副本后再次核对源文件。
    /// </summary>
    private static bool TrySaveWorkbook(string xlsxPath, byte[] original, Action<XLWorkbook> edit)
    {
        // 不关闭外部 Excel 进程。完整副本保存成功且源文件未变时才替换。
        string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(xlsxPath)),
            "~$" + Guid.NewGuid().ToString("N") + ".tmp.xlsx");
        try
        {
            RequireUnchanged(xlsxPath, original);
            // Some producers emit an empty <patternFill/>. This version of ClosedXML
            // cannot save it. Supply the default on the temporary copy only.
            File.WriteAllBytes(temp, original);
            using (var package = SpreadsheetDocument.Open(temp, true))
            {
                var fills = package.WorkbookPart?.WorkbookStylesPart?.Stylesheet?.Fills;
                if (fills != null)
                    foreach (var fill in fills.Elements<Fill>())
                        if (fill.PatternFill != null && fill.PatternFill.PatternType == null)
                            fill.PatternFill.PatternType = PatternValues.None;
            }
            using (var workbook = new XLWorkbook(temp))
            {
                edit(workbook);
                workbook.Save();
            }
            RequireUnchanged(xlsxPath, original);
            File.Replace(temp, xlsxPath, null);
            return true;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[CmdSync] 暂缓回写 {xlsxPath}：{e.Message}");
            return false;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static void MirrorRowCommandBackToExcel(string csvPath, string rowId, string command)
        => TryMirrorRowCommand(csvPath, rowId, command);

    internal static bool TryMirrorRowCommand(string csvPath, string rowId, string command)
    {
        try { return MirrorRow(csvPath, rowId, command); }
        catch (Exception e)
        {
            Debug.LogWarning($"[CmdSync] CSV 已保存，回写暂缓。{e.Message}");
            return false;
        }
    }

    private static bool MirrorRow(string csvPath, string rowId, string command)
    {
        if (string.IsNullOrEmpty(csvPath)) return false;
        rowId = rowId?.Trim() ?? "";
        if (rowId.Length == 0) return false;

        string xlsxPath;
        try { xlsxPath = LocateExcelFile(csvPath); }
        catch (IOException e) { Debug.LogError(e.Message); return false; }
        if (xlsxPath == null)
        {
            Debug.LogWarning($"[CmdSync] 未找到 {Path.GetFileNameWithoutExtension(csvPath)} 对应的 Excel 文件，" +
                             "Command 已保存到 CSV。请在 Edit → Project Settings → VNovelizer 检查配置和 Excel 源文件夹，再重试 Excel。");
            return false;
        }

        if (Path.GetExtension(xlsxPath).Equals(".xls", StringComparison.OrdinalIgnoreCase))
        {
            Debug.LogWarning($"[CmdSync] {Path.GetFileName(xlsxPath)} 为 .xls 旧格式，不支持镜像写回（请另存为 .xlsx）；CSV 侧不受影响。");
            return false;
        }

        // ---- 1. 读 xlsx：定位 rowId 的行号 + 按布局确定 Command 列（与 ConvertFile 同一规则） ----
        var book = new Book(xlsxPath);
        if (!book.ById.TryGetValue(rowId, out int index)) throw new IOException($"Excel 中没有行 {rowId}。");
        var document = new RowScriptDocument(csvPath);
        if (document.GetCommand(rowId) != command) return false;
        string sidecarPath = GetSidecarPath(csvPath);
        var snapshot = LoadCommandSnapshot(sidecarPath);
        snapshot.TryGetValue(rowId, out string baseline);

        // 只更新目标单元格。工作簿被占用时保留待同步内容。
        var excel = book.Rows[index][book.Command];
        if (excel != command && (baseline == null || baseline != excel))
            throw new Conflict(rowId, excel, command, baseline);
        if (excel == command || TrySaveWorkbook(xlsxPath, book.Original, workbook =>
        {
            var ws = workbook.Worksheet(1);
            book.CheckSheet(ws);
            book.Set(ws, rowId, command);
            if (!document.SameVersion(new RowScriptDocument(csvPath)))
                throw new IOException("CSV 同时被修改，稍后重试。");
        }))
        {
            Debug.Log($"[CmdSync] 已镜像写回行 {rowId} 的 Command 到 {Path.GetFileName(xlsxPath)}（Excel 侧视图已同步）");
        }
        else
        {
            Debug.LogWarning($"[CmdSync] 未回写 {Path.GetFileName(xlsxPath)}，请检查上方提示后重试。CSV 侧不受影响。");
            return false;
        }

        // ---- 3. 同步更新三方合并基准（sidecar）——否则下次转换会误报「两边都改」冲突 ----
        snapshot[rowId] = command ?? "";
        SaveCommandSnapshot(sidecarPath, snapshot);

        // ---- 4. 防死循环：写回更新了 xlsx 修改时间，立即刷新该文件记录 ----
        // Mirroring one row must not acknowledge unrelated pending Excel edits.
        ScriptFiles.Notify(xlsxPath);
        return true;
    }

    /// <summary>
    /// 由 CSV 路径反推同名 Excel 源文件（递归查找，重名即拒绝回写）。
    /// 找不到或配置缺失返回 null。
    /// </summary>
    internal static string LocateExcelFile(string csvPath)
    {
        if (!VNProjectConfig.TryGetInstance(out VNProjectConfig config)) return null;

        string excelFolder = config.GetExcelFolderPath();
        if (string.IsNullOrEmpty(excelFolder) || !Directory.Exists(excelFolder)) return null;

        return FindUniqueWorkbook(excelFolder, Path.GetFileNameWithoutExtension(csvPath));
    }

    internal static string FindUniqueWorkbook(string folder, string stem)
    {
        var matches = new List<string>();
        foreach (string file in ScriptFiles.Books(folder))
            if (string.Equals(Path.GetFileNameWithoutExtension(file), stem, StringComparison.OrdinalIgnoreCase))
                matches.Add(Path.GetFullPath(file));
        if (matches.Count > 1)
            throw new IOException("同名工作簿共用 CSV，已停止写入。请先重命名：\n" + string.Join("\n", matches));
        return matches.Count == 1 ? matches[0] : null;
    }

    internal static void PrepareRowEdit(string csvPath, string rowId, string previousCommand)
    {
        string file = LocateExcelFile(csvPath);
        string path = GetSidecarPath(csvPath);
        var snapshot = LoadCommandSnapshot(path);
        if (snapshot.ContainsKey(rowId)) return;
        if (!string.IsNullOrEmpty(file))
        {
            var book = new Book(file);
            if (!book.ById.TryGetValue(rowId, out var position) ||
                book.Rows[position][book.Command] != previousCommand)
                throw new Conflict(rowId, position > 0 ? book.Rows[position][book.Command] : null, previousCommand, null);
        }
        snapshot[rowId] = previousCommand;
        SaveCommandSnapshot(path, snapshot);
    }

    internal static void WriteAtomic(string path, string value)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp~";
        try
        {
            File.WriteAllText(temp, value, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static string GetSidecarPath(string csvPath) => csvPath + ".cmdmap.json";

    [System.Serializable]
    private class CommandSnapshotData
    {
        public List<RowCommandEntry> rows = new List<RowCommandEntry>();
    }

    [System.Serializable]
    private class RowCommandEntry
    {
        public string id;
        public string cmd;
    }

    internal static Dictionary<string, string> LoadCommandSnapshot(string sidecarPath)
    {
        var result = new Dictionary<string, string>();
        if (!File.Exists(sidecarPath)) return result;
        var data = JsonUtility.FromJson<CommandSnapshotData>(File.ReadAllText(sidecarPath, new UTF8Encoding(false, true)));
        if (data?.rows == null) throw new InvalidDataException($"无法读取命令基准 {sidecarPath}");
        foreach (var entry in data.rows)
            if (!string.IsNullOrEmpty(entry?.id)) result.Add(entry.id, entry.cmd ?? "");
        return result;
    }

    private static void SaveCommandSnapshot(string sidecarPath, Dictionary<string, string> commands)
    {
        var data = new CommandSnapshotData();
        foreach (var kvp in commands)
            data.rows.Add(new RowCommandEntry { id = kvp.Key, cmd = kvp.Value });
        WriteAtomic(sidecarPath, JsonUtility.ToJson(data));
    }

    private static string EscapeCsvCell(string data)
    {
        if (string.IsNullOrEmpty(data)) return "";
        // 如果包含逗号、双引号、换行符，需要加引号包裹
        if (data.Contains(",") || data.Contains("\"") || data.Contains("\r") || data.Contains("\n"))
        {
            // 将内部的双引号转义为两个双引号
            data = data.Replace("\"", "\"\"");
            return "\"" + data + "\"";
        }
        return data;
    }
}
