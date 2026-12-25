using System;
using VNovelizer.Core.Commands.Chain;

namespace VNovelizer.Editor.RowPerformanceEditor
{
    /// <summary>One grammar for clipboard, draft, graph and CSV. Offsets refer to the original document.</summary>
    public sealed class RowCommandText
    {
        public const string Marker = "@Confirm:";
        public readonly string Entry, Confirm;
        public readonly int MarkerOffset, ConfirmOffset;
        public readonly int DuplicateOffset;

        public RowCommandText(string text)
        {
            text = text ?? "";
            MarkerOffset = ScriptParser.IndexOfConfirmToken(text);
            ConfirmOffset = MarkerOffset < 0 ? text.Length : MarkerOffset + Marker.Length;
            DuplicateOffset = MarkerOffset < 0 ? -1 : ScriptParser.IndexOfConfirmToken(text, ConfirmOffset);
            Entry = MarkerOffset < 0 ? text : text.Substring(0, MarkerOffset).TrimEnd().TrimEnd('&').TrimEnd();
            while (ConfirmOffset < text.Length && char.IsWhiteSpace(text[ConfirmOffset])) ConfirmOffset++;
            Confirm = text.Substring(ConfirmOffset);
        }

        public static string Display(string entry, string confirm) =>
            string.IsNullOrEmpty(confirm) ? entry ?? "" :
            (string.IsNullOrEmpty(entry) ? "" : entry + "\n") + Marker + "\n" + confirm;

        public static string Compose(string entry, string confirm) =>
            string.IsNullOrWhiteSpace(confirm) ? entry ?? "" :
            (string.IsNullOrWhiteSpace(entry) ? "" : entry + "&") + Marker + confirm;

        public bool TryParse(out ChainParseResult entry, out ChainParseResult confirm,
            out int position, out string error)
        {
            entry = confirm = null;
            position = DuplicateOffset;
            error = null;
            if (DuplicateOffset >= 0)
            {
                error = "只能有一个 @Confirm: 分隔标记";
                return false;
            }
            if (!ValidateDelimiters(Entry, out position, out error)) return false;
            if (!ValidateDelimiters(Confirm, out position, out error))
            {
                position += ConfirmOffset;
                return false;
            }
            entry = ChainParser.Parse(Entry);
            confirm = ChainParser.Parse(Confirm);
            if (entry.Success && confirm.Success) return true;
            var issue = (entry.Success ? confirm : entry).Errors[0];
            position = Math.Max(0, issue.Position) + (entry.Success ? ConfirmOffset : 0);
            error = (entry.Success ? "确认后" : "进入时") + " · " + issue.Message;
            return false;
        }

        // The runtime accepts partial commands for backwards compatibility. Do not
        // silently serialize a truncated argument while the author is still typing.
        private static bool ValidateDelimiters(string text, out int position, out string error)
        {
            var stack = new System.Collections.Generic.Stack<int>();
            int quote = -1;
            bool afterCommand = false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (quote >= 0)
                {
                    if (ch == '\\') i++;
                    else if (ch == '"') quote = -1;
                    continue;
                }
                if (ch == '"') { quote = i; continue; }
                if (char.IsWhiteSpace(ch)) continue;
                if (afterCommand && ch != '&' && ch != ']' && !(ch == '-' && i + 1 < text.Length && text[i + 1] == '>'))
                {
                    position = i;
                    error = "命令之间需要 -> 或 &";
                    return false;
                }
                afterCommand = false;
                if (ch == '(' || ch == '{') stack.Push(i);
                if (ch != ')' && ch != '}') continue;
                if (stack.Count == 0 || text[stack.Pop()] != (ch == ')' ? '(' : '{'))
                {
                    position = i;
                    error = "括号不匹配";
                    return false;
                }
                afterCommand = stack.Count == 0;
            }
            position = quote >= 0 ? quote : stack.Count > 0 ? stack.Peek() : -1;
            error = position < 0 ? null : quote >= 0 ? "双引号未闭合" : "括号未闭合";
            return position < 0;
        }

        public static string Normalize(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            var parsed = ChainParser.Parse(value);
            return parsed.Success && parsed.Root != null ? ChainSerializer.Serialize(parsed.Root) : null;
        }
    }
}
