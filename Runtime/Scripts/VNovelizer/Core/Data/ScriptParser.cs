using System.Collections.Generic;
using System.Text;
using UnityEngine;

/// <summary>
/// 剧本解析工具类
/// </summary>
public static class ScriptParser
{
    // Canonical order matters: the engine reads positions, not dictionary keys.
    public const string WideHeader = "ID,Speaker,HeadProfile,CharLeft,CharMid_Left,CharMid,CharMid_Right,CharRight,Text,Background,BGM,Voice,Command,Note";
    public const string LegacyHeader = "ID,Speaker,HeadProfile,CharLeft,CharMid,CharRight,Text,Background,BGM,Voice,Command,Note";

    public static int CommandColumn(string[] header)
    {
        var expected = (header.Length >= 14 ? WideHeader : LegacyHeader).Split(',');
        if (header.Length < expected.Length)
            throw new System.IO.InvalidDataException("请选择 12 列旧版或 14 列新版剧本模板，保留 Note 列。");
        var names = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < header.Length; i++)
        {
            string name = header[i].Trim().TrimStart('\uFEFF').Replace("_", "");
            if (name.Length == 0 || !names.Add(name))
                throw new System.IO.InvalidDataException($"第 {i+1} 列表头为空或重复：{header[i]}");
            if (i < expected.Length && !string.Equals(name, expected[i].Replace("_", ""), System.StringComparison.OrdinalIgnoreCase))
                throw new System.IO.InvalidDataException($"第 {i+1} 列应为 {expected[i]}，实际为 {header[i]}。请按模板恢复列顺序。");
        }
        return expected.Length - 2;
    }

    public static bool IsBlankRow(string[] cells) => System.Array.TrueForAll(cells, string.IsNullOrWhiteSpace);

    public class ScriptData
    {
        public List<StoryLine> Lines = new List<StoryLine>();
        public Dictionary<string, int> IDMap = new Dictionary<string, int>();
    }

    /// <summary>
    /// 解析剧本文件（智能回退：配置的复数路径失败时自动尝试单数变体——兼容历史单数目录配置）
    /// </summary>
    public static ScriptData Parse(string fileName)
    {
        // 从配置路径加载（主路径）
        string configPath = VNProjectConfig.Instance.VNScriptResPath;
        string loadPath = configPath + "/" + fileName;
        Debug.Log($"[ScriptParser] 尝试加载剧本: {loadPath} (ConfigPath: {configPath}, FileName: {fileName})");

        // 经资源服务链加载（Addressables → Resources），键 = 配置路径 + 文件名
        TextAsset csvFile = VNResourceService.Load<TextAsset>(loadPath);

        // 智能回退：主路径失败时尝试单数变体（兼容用户工作区用 VNScript 单数目录的历史配置）
        if (csvFile == null)
        {
            string singularPath = configPath.TrimEnd('s') + "/" + fileName;
            if (singularPath != loadPath)
            {
                Debug.Log($"[ScriptParser] 主路径失败，尝试单数变体: {singularPath}");
                loadPath = singularPath;
                csvFile = VNResourceService.Load<TextAsset>(loadPath);
            }
        }

        if (csvFile == null)
        {
            Debug.LogError($"[ScriptParser] 找不到剧本文件: {loadPath}\n" +
                           $"排查步骤：\n" +
                           $"  1) 文件名是否正确（区分大小写）：\"{fileName}\"\n" +
                           $"  2) VNProjectConfig.VNScriptResPath 当前值：\"{configPath}\"（默认应为 VNovelizerRes/VNScripts）\n" +
                           $"  3) 在 Unity 编辑器中执行：Edit → Project Settings → VNovelizer → 检查开局与剧本地址，或从行演出编辑器重新试玩\n" +
                           $"  4) 使用 VNovelizer → 剧本管理器 点击\"转换\"按钮重新生成 CSV\n" +
                           $"  5) 当前资源服务链：{VNResourceService.DescribeChain()}");
            return null;
        }

        try { return ParseFromText(fileName, csvFile.text); }
        finally { VNResourceService.Release(loadPath); }
    }

    /// <summary>
    /// 【本地化重构 P1】从 CSV 文本直接解析（Editor 工具从磁盘文件读取时使用，
    /// 不经资源服务链）。与 <see cref="Parse"/> 共享同一套行分割 / 列映射 / 出口段切分逻辑。
    /// </summary>
    public static ScriptData ParseFromText(string fileName, string csvText)
    {
        ScriptData data = new ScriptData();

        if (string.IsNullOrEmpty(csvText))
        {
            Debug.LogWarning($"[ScriptParser] CSV 内容为空: {fileName}");
            return data;
        }

        // 【修复】使用改进的行分割方法，正确处理引号内的换行符
        string[] lines = SplitCSVLines(csvText, out bool complete);
        if (!complete)
        {
            Debug.LogError($"[ScriptParser] {fileName} 存在未闭合的双引号，已停止加载。");
            return data;
        }
        int headerWidth = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (string.IsNullOrEmpty(line)) continue;

            // 跳过标题行
            if (headerWidth == 0)
            {
                var header = SplitCSV(line);
                try { CommandColumn(header); }
                catch (System.IO.InvalidDataException e)
                {
                    Debug.LogError($"[ScriptParser] {fileName} {e.Message}");
                    return data;
                }
                headerWidth = header.Length;
                continue;
            }

            string[] columns = SplitCSV(line);
            if (columns.Length != headerWidth || columns.Length < 12)
            {
                Debug.LogError($"[ScriptParser] {fileName} 第 {i+1} 条记录有 {columns.Length} 列，表头为 {headerWidth} 列。已停止加载。");
                return new ScriptData();
            }
            if (IsBlankRow(columns)) continue;
            string id = columns[0].Trim();
            if (id.Length == 0)
            {
                Debug.LogError($"[ScriptParser] {fileName} 第 {i+1} 条记录缺少 ID。");
                return new ScriptData();
            }
            if (id.Length != 0 && data.IDMap.ContainsKey(id))
            {
                Debug.LogError($"[ScriptParser] {fileName} 存在重复的行 ID {id}，已停止加载。");
                return new ScriptData();
            }
            if (columns.Length >= 14) // 新 14 列格式：增加了 CharMid_Left / CharMid_Right 两个槽位列
            {
                StoryLine storyLine = new StoryLine
                {
                    ID = columns[0].Trim(),
                    Speaker = columns[1].Trim(),
                    HeadProfile = columns[2].Trim(),
                    CharLeft = columns[3].Trim(),
                    CharMid_Left = columns[4].Trim(),  // 新增：中左槽位
                    CharMid = columns[5].Trim(),
                    CharMid_Right = columns[6].Trim(), // 新增：中右槽位
                    CharRight = columns[7].Trim(),
                    Text = columns[8].Trim(),
                    Background = columns[9].Trim(),
                    BGM = columns[10].Trim(),
                    Voice = columns[11].Trim(),
                    Command = columns[12].Trim(),
                    Note = columns[13].Trim()
                };
                SplitConfirmSection(storyLine, columns[12].Trim());

                data.Lines.Add(storyLine);
                // 记录ID索引
                if (!string.IsNullOrEmpty(storyLine.ID))
                {
                    data.IDMap[storyLine.ID] = data.Lines.Count - 1;
                }
            }
            else if (columns.Length >= 12) // 旧 12 列格式（向后兼容：无 CharMid_Left / CharMid_Right 列）
            {
                StoryLine storyLine = new StoryLine
                {
                    ID = columns[0].Trim(),
                    Speaker = columns[1].Trim(),
                    HeadProfile = columns[2].Trim(), // 新增：HeadProfile 列
                    CharLeft = columns[3].Trim(),
                    CharMid_Left = "",                 // 旧格式无此列，按空槽处理（隐藏）
                    CharMid = columns[4].Trim(),
                    CharMid_Right = "",                // 旧格式无此列，按空槽处理（隐藏）
                    CharRight = columns[5].Trim(),
                    Text = columns[6].Trim(),
                    Background = columns[7].Trim(),
                    BGM = columns[8].Trim(),
                    Voice = columns[9].Trim(),
                    Command = columns[10].Trim(),
                    Note = columns[11].Trim()
                };
                SplitConfirmSection(storyLine, columns[10].Trim());

                data.Lines.Add(storyLine);
                // 记录ID索引
                if (!string.IsNullOrEmpty(storyLine.ID))
                {
                    data.IDMap[storyLine.ID] = data.Lines.Count - 1;
                }
            }
        }
        return data;
    }

    /// <summary>
    /// 正确分割CSV行，处理引号内的换行符
    /// 只有在引号外遇到换行符时才分割行
    /// </summary>
    public static string[] SplitCSVLines(string csvContent) => SplitCSVLines(csvContent, out _);

    public static string[] SplitCSVLines(string csvContent, out bool complete)
        => SplitCSVRecords(csvContent, out complete, null);

    // Editors optionally retain empty records and each original line ending.
    public static string[] SplitCSVRecords(string csvContent, out bool complete, List<string> separators)
    {
        List<string> lines = new List<string>();
        bool inQuotes = false;
        StringBuilder currentLine = new StringBuilder();

        for (int i = 0; i < csvContent.Length; i++)
        {
            char c = csvContent[i];
            char nextChar = (i + 1 < csvContent.Length) ? csvContent[i + 1] : '\0';

            if (c == '"')
            {
                // 处理转义的双引号（两个连续的双引号表示一个双引号字符）
                if (inQuotes && nextChar == '"')
                {
                    currentLine.Append(c, 2); // 分行只保留原文，转义交给 SplitCSV。
                    i++; // 跳过下一个双引号
                }
                else
                {
                    inQuotes = !inQuotes;
                    currentLine.Append(c);
                }
            }
            else if ((c == '\n' || c == '\r') && !inQuotes)
            {
                // 只有在引号外遇到换行符时才分割行
                // 处理 \r\n 的情况（Windows换行符）
                separators?.Add(c == '\r' && nextChar == '\n' ? "\r\n" : c.ToString());
                if (c == '\r' && nextChar == '\n')
                {
                    i++; // 跳过 \n
                }
                
                // 如果当前行不为空，添加到列表
                if (currentLine.Length > 0 || separators != null)
                {
                    lines.Add(currentLine.ToString());
                    currentLine.Clear();
                }
            }
            else
            {
                // 引号内的换行符或其他字符，直接添加到当前行
                currentLine.Append(c);
            }
        }

        // 添加最后一行（如果有内容）
        if (currentLine.Length > 0)
        {
            lines.Add(currentLine.ToString());
        }

        complete = !inQuotes;
        return lines.ToArray();
    }

    /// <summary>
    /// 分割CSV行中的各个字段，处理引号内的逗号
    /// </summary>
    public static string[] SplitCSV(string line)
    {
        List<string> fields = new List<string>();
        bool inQuotes = false;
        StringBuilder currentField = new StringBuilder();

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            char nextChar = (i + 1 < line.Length) ? line[i + 1] : '\0';

            if (c == '"')
            {
                // 处理转义的双引号（两个连续的双引号表示一个双引号字符）
                if (inQuotes && nextChar == '"')
                {
                    currentField.Append('"');
                    i++; // 跳过下一个双引号
                }
                else
                {
                    inQuotes = !inQuotes;
                    // 不添加引号本身到字段内容中（CSV标准）
                }
            }
            else if (c == ',' && !inQuotes)
            {
                // 只有在引号外遇到逗号时才分割字段
                fields.Add(currentField.ToString());
                currentField.Clear();
            }
            else
            {
                currentField.Append(c);
            }
        }
        
        // 添加最后一个字段
        fields.Add(currentField.ToString());
        return fields.ToArray();
    }

    // ==================== [Confirm 出口] Command 列切分 ====================

    /// <summary>@Confirm: 标记（大小写不敏感匹配）</summary>
    private const string ConfirmToken = "@confirm:";

    /// <summary>
    /// 将 Command 列原始内容按第一个 @Confirm: 切分为进入段（line.Command）与出口段（line.ConfirmCommands）。
    /// 写法：shake(0.5)&@Confirm:jump(1010) —— @Confirm: 之前为进入行时执行的命令，之后为用户确认推进时执行的命令。
    /// 规则：
    ///   · 未出现 @Confirm: 时 ConfirmCommands 为空，行为与旧剧本完全一致；
    ///   · 出现多个 @Confirm: 时报错，仅第一个生效（容错继续解析）；
    ///   · R11 起出口段允许 choice（「点击 → 弹出选择」语义，AdvanceAfterConfirmDone 等待选择）；
    ///     进入段含 choice 时警告出口不会触发；
    ///   · 引号内的 @Confirm: 视为字面文本，不参与切分（如 showprompt("@Confirm: 是标记")）。
    /// </summary>
    private static void SplitConfirmSection(StoryLine line, string rawCommand)
    {
        line.Command = "";
        line.ConfirmCommands = "";
        if (string.IsNullOrEmpty(rawCommand)) return;

        int idx = IndexOfConfirmToken(rawCommand, 0);
        if (idx < 0)
        {
            line.Command = rawCommand; // 无出口段：保持旧语义
            return;
        }

        // 进入段：去掉 @Confirm: 前残留的分隔符 & 与空白
        line.Command = rawCommand.Substring(0, idx).Trim().TrimEnd('&').Trim();

        // 出口段：第一个 @Confirm: 之后的全部内容（含后续 &）
        string rest = rawCommand.Substring(idx + ConfirmToken.Length);

        int second = IndexOfConfirmToken(rest, 0);
        if (second >= 0)
        {
            Debug.LogError($"[ScriptParser] 行 {line.ID}: Command 列包含多个 @Confirm:（仅第一个生效），请移除多余标记。");
            rest = rest.Substring(0, second);
        }
        line.ConfirmCommands = rest.Trim();

        // 语义校验：choice 与 @Confirm 的互斥关系
        // R11 修订：出口段允许 choice——@Confirm 本来就是「玩家点击后才执行」的段，
        // 出口段链尾放 choice 的语义是「点击 → 弹出选择」（如确认对话框）。
        // AdvanceAfterConfirmDone 有 Choice 状态兜底（等待选择，不强行推进）。
        if (!string.IsNullOrEmpty(line.ConfirmCommands) &&
            ContainsChoiceCommand(line.Command))
        {
            Debug.LogWarning($"[ScriptParser] 行 {line.ID}: 进入段含 choice 命令，Choice 状态会拦截普通点击，本行 @Confirm: 出口段将不会执行（choice 选项命令优先生效）。");
        }
    }

    /// <summary>
    /// 引号感知地查找 @Confirm: 标记位置（大小写不敏感），未找到返回 -1。
    /// 引号内的 @Confirm: 属命令参数中的字面文本（如 showprompt("下一步 @Confirm: 说明")），
    /// 若按裸 IndexOf 切分会把一条完整命令劈成两半，产生语法错误。
    /// 转义序列 \" 不视为引号结束（与 ChainLexer 的引号处理规则一致）。
    /// </summary>
    public static int IndexOfConfirmToken(string source, int startIndex = 0)
    {
        if (string.IsNullOrEmpty(source)) return -1;

        bool inQuote = false;
        for (int i = startIndex; i < source.Length; i++)
        {
            char c = source[i];

            if (inQuote)
            {
                if (c == '\\') { i++; continue; }   // 跳过被转义字符（i++ 越界由 for 条件兜住）
                if (c == '"') inQuote = false;
                continue;
            }

            if (c == '"') { inQuote = true; continue; }

            if (c == '@' && i + ConfirmToken.Length <= source.Length &&
                string.Compare(source, i, ConfirmToken, 0, ConfirmToken.Length,
                    System.StringComparison.OrdinalIgnoreCase) == 0)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>粗粒度检测命令串中是否含 choice 命令（与 VNManager.ContainsChoiceCommand 同规则）</summary>
    private static bool ContainsChoiceCommand(string commandString)
    {
        return VNovelizer.Core.Commands.Chain.ChainParser.ContainsChoice(commandString);
    }
}