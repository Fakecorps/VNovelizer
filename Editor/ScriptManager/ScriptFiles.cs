using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using VNovelizer.Editor.RowPerformanceEditor;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("VNovelizer.Tests.Editor")]

/// <summary>All editor entry points share the same workbook inventory and output names.</summary>
internal static class ScriptFiles
{
    internal static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    internal static IEnumerable<string> Books(string folder) =>
        Directory.EnumerateFiles(Path.GetFullPath(folder), "*", SearchOption.AllDirectories)
            .Where(p => !Path.GetFileName(p).StartsWith("~$", StringComparison.Ordinal) &&
                (Paths.Equals(Path.GetExtension(p), ".xls") || Paths.Equals(Path.GetExtension(p), ".xlsx")))
            .OrderBy(p => p, Paths);

    internal static string AssetPath(string path)
    {
        var relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), Path.GetFullPath(path)).Replace('\\','/');
        if (!relative.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择 Assets 内的路径。");
        return relative;
    }

    internal static string Csv(string book, string output) =>
        Path.Combine(output, Path.GetFileNameWithoutExtension(book)+".csv").Replace('\\','/');

    internal static readonly Dictionary<string,string> Failures = new Dictionary<string,string>(Paths);
    internal static event Action Changed;
    internal static void Notify(string book, string error = null)
    {
        string key = Path.GetFullPath(book);
        if (error == null) Failures.Remove(key); else Failures[key] = error;
        Changed?.Invoke();
    }

    internal static void Review(string csvPath)
    {
        try
        {
            string path = ExcelToCsvConverter.LocateExcelFile(csvPath);
            if (path == null) throw new IOException("未找到同名工作簿，请检查 Excel 源目录。");
            ScriptSyncWindow.Open(path, Path.GetDirectoryName(csvPath));
        }
        catch (Exception e) { EditorUtility.DisplayDialog("无法核对", e.Message, "确定"); }
    }

    internal static string NewName(string value, string extension)
    {
        value = (value ?? "").Trim();
        if (value.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) value = value.Substring(0, value.Length - extension.Length).Trim();
        if (string.IsNullOrWhiteSpace(value) || value.EndsWith(".") || value.StartsWith("~$") ||
            value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || value.Contains("/") || value.Contains("\\"))
            throw new IOException("请填写有效的剧本名。");
        return value;
    }

    internal static void Change(FileInfo file, string newName) =>
        ChangeWithPreview(file, newName, EditorUtility.DisplayDialog);

    private static void ChangeWithPreview(FileInfo file, string newName, Func<string,string,string,string,bool> confirm)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) throw new IOException("请先退出试玩。");
        var cfg = VNProjectConfig.Instance;
        string folder = cfg.GetCsvOutputPath();
        if (!Directory.Exists(folder)) throw new IOException("请检查 CSV 输出目录。");
        string old = Path.GetFileNameWithoutExtension(file.Name);
        string book = AssetPath(file.FullName);
        string csv = Csv(book,folder);
        bool isDefault = Paths.Equals(old, cfg.DefaultScriptName?.Trim());
        bool trash = newName == null;
        if (!trash)
        {
            newName = NewName(newName,file.Extension);
            if (Paths.Equals(old,newName)) return;
            if (ExcelToCsvConverter.FindUniqueWorkbook(cfg.GetExcelFolderPath(),newName) != null)
                throw new IOException("新名称已被其他工作簿使用。");
        }
        if (!Paths.Equals(ExcelToCsvConverter.FindUniqueWorkbook(cfg.GetExcelFolderPath(),old),file.FullName))
            throw new IOException("剧本已移动，请刷新列表。");
        RowPerfEditorWindow.CheckFileOperation(csv);
        if (File.Exists(csv))
        {
            var bookData = new ExcelToCsvConverter.Book(book);
            var document = new RowScriptDocument(csv);
            foreach (var row in document.Rows)
                if (!bookData.ById.TryGetValue(row[0].Trim(),out int i) ||
                    bookData.Rows[i][bookData.Command] != row[document.CommandIndex])
                    throw new IOException("源表与 CSV 仍有差异，请先点「核对」同步。");
        }
        string backup = Path.Combine("VNovelizerBackups",DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,8));
        var moves = new Dictionary<string,string>(Paths);
        var translations = new Dictionary<string,string>(Paths);
        void Add(string source, string target, bool translation=false)
        {
            if (!File.Exists(source)) return;
            string from=AssetPath(source);
            string to=trash ? Path.Combine(backup,from) : AssetPath(target);
            if (Directory.Exists(to) || File.Exists(to) || File.Exists(to+".meta")) throw new IOException("目标已存在："+to);
            moves.Add(from,to);
            if (!trash && translation) translations.Add(from,RenameKeys(from,old,newName));
        }
        Add(book, Path.Combine(file.DirectoryName,newName+file.Extension));
        foreach (string extension in new[]{"",".cmdmap.json",".graphpos.json"})
            Add(csv+extension,Path.Combine(folder,newName+".csv"+extension));

        string root=cfg.GetTranslationFolderPath();
        if (Directory.Exists(root))
        {
            foreach (var dir in Directory.EnumerateDirectories(root))
                Add(Path.Combine(dir,old+".csv"),Path.Combine(dir,newName+".csv"),true);
            foreach (var locale in cfg.GetTargetLocales())
                Add(VNTranslationTablePaths.GetLegacyTableAssetPath(cfg,old,locale),
                    VNTranslationTablePaths.GetLegacyTableAssetPath(cfg,newName,locale),true);
        }
        var refs = ScriptReferences.Find(old, book, csv).ToList();
        var prompt = string.Join("\n",moves.Keys) + "\n\n将备份到 "+backup+
            "\n旧存档、画廊和其他剧本中的名称不会自动替换。";
        if (isDefault) prompt += trash
            ? "\n这是默认开局，移入回收站后需恢复剧本或重新设置开局。"
            : "\n项目默认开局将同步改名。";
        if (refs.Count>0) prompt+="\n可能引用原名的剧本\n"+string.Join("\n",refs);
        if (!confirm(trash?"移入剧本回收站":"改名为 "+newName,prompt,trash?"移入回收站":"备份并改名","取消")) return;

        // Check every file before moving the first one. No asset import during the transaction.
        foreach (string path in moves.Keys)
            using (File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) { }
        var moved=new List<string>();
        Directory.CreateDirectory(backup);
        AssetDatabase.DisallowAutoRefresh();
        try
        {
            foreach (string path in moves.Keys)
            {
                string saved=Path.Combine(backup,path);
                Directory.CreateDirectory(Path.GetDirectoryName(saved));
                if (!trash)
                {
                    File.Copy(path,saved);
                    if (File.Exists(path+".meta")) File.Copy(path+".meta",saved+".meta");
                }
                File.Move(path,moves[path]);
                moved.Add(path);
                if (File.Exists(path+".meta")) File.Move(path+".meta",moves[path]+".meta");
                if (translations.TryGetValue(path,out string text)) File.WriteAllText(moves[path],text,new UTF8Encoding(true));
            }
            if (trash) File.WriteAllLines(Path.Combine(backup, TrashList), moves.Keys);
        }
        catch
        {
            moved.Reverse();
            foreach (string path in moved)
            {
                if (translations.ContainsKey(path)) File.Copy(Path.Combine(backup,path),moves[path],true);
                File.Move(moves[path],path);
                if (File.Exists(moves[path]+".meta")) File.Move(moves[path]+".meta",path+".meta");
            }
            throw;
        }
        finally { AssetDatabase.AllowAutoRefresh(); AssetDatabase.Refresh(); }
        RowPerfEditorWindow.AfterFileOperation(csv,trash ? null : Path.Combine(folder,newName+".csv").Replace('\\','/'));
        if (isDefault && !trash)
        {
            cfg.DefaultScriptName = newName;
            EditorUtility.SetDirty(cfg);
            AssetDatabase.SaveAssetIfDirty(cfg);
        }
        if (!trash && moves.TryGetValue(csv,out string renamed))
            VNAddressablesRegistrar.RegisterAssetAtPath(renamed,cfg.VNScriptResPath+"/"+newName);
        Debug.Log($"[VNovelizer] 原文件和元数据备份：{Path.GetFullPath(backup)}");
        Notify(book);
    }

    private const string TrashList = "removed.txt";

    internal static void ShowRestoreMenu()
    {
        var menu = new GenericMenu();
        bool any = false;
        if (Directory.Exists("VNovelizerBackups"))
        {
            foreach (var folder in Directory.GetDirectories("VNovelizerBackups").OrderByDescending(x => x))
            {
                string list = Path.Combine(folder, TrashList);
                if (!File.Exists(list)) continue;
                string name = Path.GetFileName(File.ReadLines(list).FirstOrDefault());
                menu.AddItem(new GUIContent(name + " · " + Path.GetFileName(folder)), false, () =>
                {
                    try { Restore(folder, EditorUtility.DisplayDialog); }
                    catch (Exception e) { EditorUtility.DisplayDialog("恢复未完成", e.Message, "确定"); }
                });
                any = true;
            }
        }
        if (!any) menu.AddDisabledItem(new GUIContent("回收站为空"));
        menu.ShowAsContext();
    }

    private static void Restore(string folder, Func<string,string,string,string,bool> confirm)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) throw new IOException("请先退出试玩。");
        var cfg = VNProjectConfig.Instance;
        var list = Path.Combine(folder, TrashList);
        var files = File.ReadAllLines(list);
        var targets = new HashSet<string>(Paths);
        foreach (string path in files)
        {
            if (!string.Equals(AssetPath(path), path, StringComparison.Ordinal) || !targets.Add(path) ||
                !new[] { ".xlsx", ".xls", ".csv", ".csv.cmdmap.json", ".csv.graphpos.json" }
                    .Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("回收站清单无效，请查看备份目录。");
            if (!File.Exists(Path.Combine(folder, path)) || File.Exists(path) || File.Exists(path + ".meta"))
                throw new IOException("原位置被占用或备份缺失，未覆盖文件。\n" + path);
        }
        string book = files.Single(p => Paths.Equals(Path.GetExtension(p), ".xls") || Paths.Equals(Path.GetExtension(p), ".xlsx"));
        string name = Path.GetFileNameWithoutExtension(book);
        if (ExcelToCsvConverter.FindUniqueWorkbook(cfg.GetExcelFolderPath(), name) != null)
            throw new IOException("已有同名剧本，请先改名或移走。");
        string csv = Csv(book, cfg.GetCsvOutputPath());
        RowPerfEditorWindow.CheckFileOperation(csv);
        if (!confirm("恢复剧本 " + name, string.Join("\n", files), "恢复到原位置", "取消")) return;

        var restored = new Stack<string>();
        AssetDatabase.DisallowAutoRefresh();
        try
        {
            foreach (string path in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                foreach (string entry in new[] { path, path + ".meta" })
                {
                    string source = Path.Combine(folder, entry);
                    if (entry != path && !File.Exists(source)) continue;
                    File.Move(source, entry);
                    restored.Push(entry);
                }
            }
            File.Move(list, Path.Combine(folder, "restored.txt"));
        }
        catch
        {
            foreach (string path in restored) File.Move(path, Path.Combine(folder, path));
            throw;
        }
        finally { AssetDatabase.AllowAutoRefresh(); AssetDatabase.Refresh(); }

        if (targets.Contains(csv)) VNAddressablesRegistrar.TryAutoRegister(csv, cfg.VNScriptResPath + "/" + name);
        Notify(book);
    }

    internal static string RenameKeys(string source,string old,string next)
    {
        string[] rows=ScriptParser.SplitCSVLines(File.ReadAllText(source,new UTF8Encoding(false,true)),out bool valid);
        if (!valid || rows.Length==0) throw new IOException("翻译表格式错误："+source);
        var seen=new HashSet<string>();
        int width=ScriptParser.SplitCSV(rows[0]).Length;
        for (int i=1;i<rows.Length;i++)
        {
            if (string.IsNullOrWhiteSpace(rows[i])) continue;
            var cells=ScriptParser.SplitCSV(rows[i]);
            if (cells.Length!=width) throw new IOException("翻译表记录宽度不一致："+source);
            if (cells[0].StartsWith(old+".",StringComparison.Ordinal)) cells[0]=next+cells[0].Substring(old.Length);
            if (!seen.Add(cells[0])) throw new IOException("翻译键冲突："+cells[0]);
            rows[i]=string.Join(",",cells.Select(VNTranslationTemplateGenerator.EscapeCsvField));
        }
        return string.Join("\n",rows)+"\n";
    }
}
