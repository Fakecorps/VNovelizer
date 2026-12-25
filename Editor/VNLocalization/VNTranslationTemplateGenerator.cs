using System.Collections.Generic;
using System.IO;
using System;
using System.Linq;
using System.Text;
using UnityEngine;

/// <summary>
/// 【本地化重构 P1】翻译表模板生成器：从剧本 CSV 为每个目标语言生成/更新模板 CSV。
///
/// <para>格式：<c>ID, Text_Origin, {locale}</c></para>
///
/// <para>增量语义（译文安全第一）：</para>
/// <list type="bullet">
/// <item>新条目：追加（译文列留空）；</item>
/// <item>已有条目：仅更新 Text_Origin（原文变化时），<b>译文列永不动</b>；</item>
/// <item>消失条目（行 ID 删除/改动）：保留原行并追加在末尾（译文保留，作者手删）。</item>
/// </list>
///
/// <para>挂点：ScriptManager 的 Excel → CSV 转换流程尾部（见 ScriptManager）。</para>
/// </summary>
public static class VNTranslationTemplateGenerator
{
    /// <summary>为剧本生成全部目标语言的模板（转换流程调用）。返回生成的模板文件路径列表。</summary>
    public static List<string> GenerateTemplatesForScript(string scriptName, string csvText)
    {
        var generated = new List<string>();
        var config = VNProjectConfig.Instance;
        if (config == null || !config.EnableLocalization)
            return generated;

        foreach (var locale in config.GetTargetLocales())
        {
            string path = GenerateTemplate(scriptName, locale, csvText);
            if (!string.IsNullOrEmpty(path))
                generated.Add(path);
        }
        return generated;
    }

    /// <summary>为剧本 + 目标语言生成/更新模板。返回模板文件路径（失败返回 null）。</summary>
    public static string GenerateTemplate(string scriptName, string locale, string csvText)
    {
        var config = VNProjectConfig.Instance;
        if (config == null || string.IsNullOrEmpty(scriptName) || string.IsNullOrEmpty(locale))
            return null;

        // 【按语言文件夹分类】模板写入 {TranslationFolder}/{locale}/{script}.csv；
        // 旧扁平 {script}_{locale}.csv 的译文兜底合并（译文永不丢），旧文件本身由迁移工具/迁移视图处理。
        string path = Path.GetFullPath(VNTranslationTablePaths.GetTableAssetPath(config, scriptName, locale));

        // 1) 扫描剧本条目（key + 原文，有序）
        var entries = VNLocalizationScriptScanner.ScanScriptCsv(scriptName, csvText);
        if (entries.Count == 0)
        {
            Debug.LogWarning($"[VNTranslationTemplateGenerator] 剧本 {scriptName} 无可本地化条目，跳过模板生成。");
            return null;
        }

        // 2) 读旧模板的译文（key -> 译文）：新结构路径优先，旧扁平路径兜底合并
        var original = File.Exists(path) ? File.ReadAllBytes(path) : null;
        var oldTranslations = new Dictionary<string, string[]>();
        string[] headers = null;
        ReadOldTemplate(path, locale, oldTranslations, ref headers);
        string legacyPath = Path.GetFullPath(VNTranslationTablePaths.GetLegacyTableAssetPath(config, scriptName, locale));
        if (!string.Equals(path, legacyPath, StringComparison.OrdinalIgnoreCase))
            ReadOldTemplate(legacyPath, locale, oldTranslations, ref headers);
        headers ??= new[] { "ID", "Text_Origin", locale };
        var sb = new StringBuilder();
        void Append(string[] row) => sb.AppendLine(string.Join(",", row.Select(EscapeCsvField)));
        Append(headers);
        var seenKeys = new Dictionary<string, string>();
        foreach (var entry in entries)
        {
            if (string.IsNullOrEmpty(entry.Key))
                continue;
            if (seenKeys.TryGetValue(entry.Key, out string origin))
            {
                if (origin == entry.TextOrigin) continue;
                Debug.LogError($"[VNLocalization] 键 {entry.Key} 对应多个原文，已停止覆盖翻译表。请检查重复行 ID。");
                return null;
            }
            seenKeys.Add(entry.Key, entry.TextOrigin);
            if (!oldTranslations.TryGetValue(entry.Key, out var row)) row = new string[headers.Length];
            row[0] = entry.Key;
            row[1] = entry.TextOrigin ?? "";
            Append(row);
        }
        // Keep obsolete rows, including reviewer-only annotations.
        foreach (var pair in oldTranslations)
            if (!seenKeys.ContainsKey(pair.Key)) Append(pair.Value);

        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp~";
        try
        {
            File.WriteAllText(temp, sb.ToString(), new UTF8Encoding(true));
            if (original == null) File.Move(temp, path);
            else
            {
                if (!File.ReadAllBytes(path).SequenceEqual(original)) throw new IOException("译表已由其他工具修改，请重试。");
                if (!File.ReadAllBytes(temp).SequenceEqual(original))
                    File.Replace(temp, path, path + "." + Guid.NewGuid().ToString("N") + ".bak~");
            }
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return path;
    }

    internal static void ReadOldTemplate(string path, string locale, Dictionary<string,string[]> map, ref string[] header)
    {
        if (!File.Exists(path)) return;
        var lines = ScriptParser.SplitCSVLines(File.ReadAllText(path, new UTF8Encoding(false, true)), out bool complete);
        if (!complete || lines.Length == 0) throw new InvalidDataException($"译表为空或引号不完整，已停止生成：{path}");
        var names = ScriptParser.SplitCSV(lines[0]);
        if (names.Length < 3 || !names[0].Equals("ID",StringComparison.OrdinalIgnoreCase) ||
            !names[1].Equals("Text_Origin",StringComparison.OrdinalIgnoreCase) ||
            !names[2].Equals(locale,StringComparison.OrdinalIgnoreCase) ||
            names.Any(string.IsNullOrWhiteSpace) || names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length ||
            (header != null && !header.SequenceEqual(names)))
            throw new InvalidDataException($"请核对译表表头和语言：{path}");
        header = names;
        for (int i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var row = ScriptParser.SplitCSV(lines[i]);
            string key = row[0].Trim();
            if (key.Length == 0 || row.Length != header.Length)
                throw new InvalidDataException($"译表第 {i+1} 条记录缺少 ID 或列数错误：{path}");
            if (map.TryGetValue(key, out var other) && !other.SequenceEqual(row))
                throw new InvalidDataException($"译表键 {key} 有不同版本，请手动核对后重试：{path}");
            map[key] = row;
        }
    }

    public static string EscapeCsvField(string field)
    {
        if (field == null)
            return "";
        if (field.IndexOf(',') >= 0 || field.IndexOf('"') >= 0 ||
            field.IndexOf('\n') >= 0 || field.IndexOf('\r') >= 0)
        {
            return "\"" + field.Replace("\"", "\"\"") + "\"";
        }
        return field;
    }
}
