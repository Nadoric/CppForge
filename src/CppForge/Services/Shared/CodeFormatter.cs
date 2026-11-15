using System.Text;
using System.Text.RegularExpressions;

namespace CppForge.Services;

public sealed class FormatOptions
{
    public string IndentUnit { get; set; } = "    ";
    /// <summary>运算符两侧补空格（= == += && 等）以及逗号后补空格。</summary>
    public bool PadOperators { get; set; } = true;
    /// <summary>if/for/while/switch 与括号之间补空格。</summary>
    public bool PadKeywords { get; set; } = true;
    /// <summary>switch 内 case 下的语句再缩进一级。</summary>
    public bool IndentCaseBody { get; set; } = true;
}

/// <summary>
/// 内置代码格式化（未安装 astyle / clang-format 时使用）：
/// 按花括号/括号层级重新缩进，处理 case 标签、访问说明符、无花括号的 if/for/while 单语句，
/// 跳过字符串、注释、原始字符串和预处理续行，可选地规范运算符和关键字空格，并去掉行尾空白。
/// </summary>
public static class CodeFormatter
{
    enum BraceKind { Normal, Switch, Class }

    static readonly Regex HeaderRe = new(@"^(if|for|while|else\s+if|switch)\b.*\)$|^(else|do)$", RegexOptions.Compiled);
    static readonly Regex CaseRe = new(@"^(case\b.*|default\s*):(?!:)", RegexOptions.Compiled);
    static readonly Regex AccessRe = new(@"^(public|private|protected)\s*:(?!:)", RegexOptions.Compiled);
    static readonly Regex ClassHeadRe = new(@"\b(class|struct|union)\b[^;()]*$", RegexOptions.Compiled);

    public static string Format(string text, FormatOptions? opt = null)
    {
        opt ??= new FormatOptions();
        var nl = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var output = new List<string>(lines.Length);
        var braces = new Stack<(BraceKind kind, bool caseSeen)>();
        int paren = 0;
        int pendingSingle = 0;
        bool inBlockComment = false;
        bool inRawString = false;
        string rawDelim = "";
        bool macroContinuation = false;
        string pendingHeadKind = ""; // 上一行出现了 switch/class 头但 { 在下一行

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd(' ', '\t', '\r');
            if (inRawString)
            {
                output.Add(raw.TrimEnd('\r'));
                int e = line.IndexOf(")" + rawDelim + "\"", StringComparison.Ordinal);
                if (e >= 0) inRawString = false;
                continue;
            }
            if (macroContinuation)
            {
                output.Add(line);
                macroContinuation = line.EndsWith('\\');
                continue;
            }
            if (inBlockComment)
            {
                // 注释中间行：保持原样，仅去行尾空白
                output.Add(line);
                if (line.Contains("*/")) inBlockComment = false;
                continue;
            }
            var trimmed = line.TrimStart();
            if (trimmed.Length == 0) { output.Add(""); continue; }
            if (trimmed.StartsWith('#'))
            {
                output.Add(NormalizePreproc(trimmed));
                macroContinuation = trimmed.EndsWith('\\');
                continue;
            }

            // 计算本行缩进
            int depth = braces.Count;
            bool startsClose = trimmed.StartsWith('}');
            if (startsClose && depth > 0) depth--;
            int extra = 0;
            var top = braces.Count > 0 ? braces.Peek() : (BraceKind.Normal, false);
            bool isCase = CaseRe.IsMatch(trimmed);
            bool isAccess = AccessRe.IsMatch(trimmed);
            if (!startsClose && braces.Count > 0)
            {
                if (top.Item1 == BraceKind.Switch && opt.IndentCaseBody && top.Item2 && !isCase) extra++;
                if (top.Item1 == BraceKind.Class && isAccess) depth = Math.Max(0, depth - 1);
            }
            if (paren > 0) extra++;
            if (pendingSingle > 0 && !trimmed.StartsWith('{')) extra += pendingSingle;
            string code = opt.PadOperators || opt.PadKeywords ? Respace(trimmed, opt) : trimmed;
            var indent = string.Concat(Enumerable.Repeat(opt.IndentUnit, Math.Max(0, depth + extra)));
            output.Add(indent + code);

            // 扫描本行，更新状态
            var stripped = ScanLine(code, ref inBlockComment, ref inRawString, ref rawDelim, out var events);
            if (isCase && braces.Count > 0 && braces.Peek().kind == BraceKind.Switch)
            {
                var b = braces.Pop();
                braces.Push((b.kind, true));
            }
            var headKind = Regex.IsMatch(stripped, @"^switch\b") ? "switch" : ClassHeadRe.IsMatch(stripped) && !stripped.Contains('=') ? "class" : "";
            if (headKind == "" && pendingHeadKind != "" && stripped.StartsWith('{')) headKind = pendingHeadKind;
            foreach (var ev in events)
            {
                switch (ev)
                {
                    case '{':
                        braces.Push((headKind switch { "switch" => BraceKind.Switch, "class" => BraceKind.Class, _ => BraceKind.Normal }, false));
                        headKind = "";
                        pendingSingle = 0;
                        break;
                    case '}':
                        if (braces.Count > 0) braces.Pop();
                        break;
                    case '(': paren++; break;
                    case ')': if (paren > 0) paren--; break;
                }
            }
            pendingHeadKind = events.Contains('{') ? "" : (Regex.IsMatch(stripped, @"^switch\b") ? "switch" : ClassHeadRe.IsMatch(stripped) && !stripped.EndsWith(';') ? "class" : "");
            var s = stripped.TrimEnd();
            if (paren == 0)
            {
                if (HeaderRe.IsMatch(s) && !s.EndsWith(';')) pendingSingle++;
                else if (s.EndsWith(';') || s.EndsWith('}') || s.EndsWith('{')) pendingSingle = 0;
                if (s.StartsWith("else") && s.EndsWith(';')) pendingSingle = 0;
            }
        }
        var result = string.Join(nl, output);
        return result;
    }

    static string NormalizePreproc(string t)
    {
        // "#  include" -> "#include"
        int i = 1;
        while (i < t.Length && (t[i] == ' ' || t[i] == '\t')) i++;
        return "#" + t[i..];
    }

    /// <summary>扫描一行：返回去掉字符串/注释内容后的代码，以及按顺序出现的 { } ( ) 事件。</summary>
    static string ScanLine(string line, ref bool inBlock, ref bool inRaw, ref string rawDelim, out List<char> events)
    {
        events = new List<char>();
        var sb = new StringBuilder();
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inBlock)
            {
                if (c == '*' && i + 1 < line.Length && line[i + 1] == '/') { inBlock = false; i++; }
                continue;
            }
            if (c == '/' && i + 1 < line.Length && line[i + 1] == '/') break;
            if (c == '/' && i + 1 < line.Length && line[i + 1] == '*') { inBlock = true; i++; continue; }
            if (c == 'R' && i + 1 < line.Length && line[i + 1] == '"' && (i == 0 || !char.IsLetterOrDigit(line[i - 1]) || line[i - 1] is 'u' or 'U' or 'L' or '8'))
            {
                int p = line.IndexOf('(', i + 2);
                if (p > 0)
                {
                    var delim = line.Substring(i + 2, p - i - 2);
                    int e = line.IndexOf(")" + delim + "\"", p, StringComparison.Ordinal);
                    sb.Append("\"\"");
                    if (e < 0) { inRaw = true; rawDelim = delim; return sb.ToString(); }
                    i = e + delim.Length + 1;
                    continue;
                }
            }
            if (c == '"' || c == '\'')
            {
                char q = c;
                sb.Append(q);
                i++;
                while (i < line.Length && line[i] != q) { if (line[i] == '\\') i++; i++; }
                sb.Append(q);
                continue;
            }
            if (c is '{' or '}' or '(' or ')') events.Add(c);
            sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    static readonly string[] Ops = { "<<=", ">>=", "<<", ">>", "==", "!=", "<=", ">=", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "&&", "||", "=" };
    static readonly HashSet<string> Keywords = new() { "if", "for", "while", "switch", "catch", "return" };

    /// <summary>规范一行代码中（字符串和注释之外）的空格。</summary>
    static string Respace(string line, FormatOptions opt)
    {
        var sb = new StringBuilder();
        int n = line.Length;
        int angle = 0;
        bool templateNext = false;
        int parenDepth = 0, kwDepth = -1;
        for (int i = 0; i < n; i++)
        {
            char c = line[i];
            bool tn = templateNext;
            if (c != ' ') templateNext = false;
            // 注释：原样保留剩余部分
            if (c == '/' && i + 1 < n && (line[i + 1] == '/' || line[i + 1] == '*'))
            {
                if (line[i + 1] == '*')
                {
                    int e = line.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (e >= 0) { sb.Append(line, i, e + 2 - i); i = e + 1; continue; }
                }
                if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
                sb.Append(line, i, n - i);
                break;
            }
            if (c == 'R' && i + 1 < n && line[i + 1] == '"')
            {
                int p = line.IndexOf('(', i + 2);
                if (p > 0)
                {
                    var delim = line.Substring(i + 2, p - i - 2);
                    int e = line.IndexOf(")" + delim + "\"", p, StringComparison.Ordinal);
                    int end = e < 0 ? n : e + delim.Length + 2;
                    sb.Append(line, i, end - i);
                    i = end - 1;
                    continue;
                }
            }
            if (c == '"' || c == '\'')
            {
                int j = i + 1;
                while (j < n && line[j] != c) { if (line[j] == '\\') j++; j++; }
                int end = Math.Min(n, j + 1);
                sb.Append(line, i, end - i);
                i = end - 1;
                continue;
            }
            if (char.IsLetter(c) || c == '_')
            {
                int j = i;
                while (j < n && (char.IsLetterOrDigit(line[j]) || line[j] == '_')) j++;
                var word = line[i..j];
                sb.Append(word);
                i = j - 1;
                if (opt.PadKeywords && Keywords.Contains(word) && word != "return")
                {
                    int k = j;
                    while (k < n && line[k] == ' ') k++;
                    if (k < n && line[k] == '(') { sb.Append(' '); i = k - 1; if (kwDepth < 0) kwDepth = parenDepth; }
                }
                if (word is "template" or "vector" or "map" or "set" or "pair" or "array" or "queue" or "stack" or "priority_queue" or "deque" or "list" or "function" or "tuple" or "unordered_map" or "unordered_set" or "multiset" or "multimap" or "static_cast" or "dynamic_cast" or "reinterpret_cast" or "const_cast" or "unique_ptr" or "shared_ptr")
                    templateNext = true;
                continue;
            }
            if (c == '(') parenDepth++;
            if (c == ')')
            {
                parenDepth--;
                sb.Append(c);
                if (parenDepth == kwDepth)
                {
                    kwDepth = -1;
                    if (i + 1 < n && (char.IsLetterOrDigit(line[i + 1]) || line[i + 1] == '_')) sb.Append(' ');
                }
                continue;
            }
            if (!opt.PadOperators) { sb.Append(c); continue; }
            if (c == '-' && i + 1 < n && line[i + 1] == '>') { TrimTrailingSpace(sb); sb.Append("->"); i++; continue; }
            if (c == '<' && (angle > 0 || tn || IsTemplateOpen(line, i, sb))) { TrimTrailingSpace(sb); angle++; sb.Append(c); continue; }
            if (c == '>' && angle > 0) { TrimTrailingSpace(sb); angle--; sb.Append(c); continue; }
            if (c == '{')
            {
                var b = sb.ToString().TrimEnd();
                if (b.EndsWith(')') || Regex.IsMatch(b, @"\b(else|do|try|const|override|noexcept|final)$"))
                {
                    TrimTrailingSpace(sb);
                    sb.Append(" {");
                    continue;
                }
            }
            if (c == ',')
            {
                TrimTrailingSpace(sb);
                sb.Append(", ");
                while (i + 1 < n && line[i + 1] == ' ') i++;
                continue;
            }
            string? op = null;
            foreach (var o in Ops)
                if (string.CompareOrdinal(line, i, o, 0, o.Length) == 0) { op = o; break; }
            if (op != null)
            {
                bool skip = false;
                var before = sb.ToString().TrimEnd();
                if (before.EndsWith("operator")) skip = true;               // operator==
                if ((op == "<<" || op == ">>") && before.Length == 0) skip = true;
                if (op == "=" && (before.EndsWith('[') || (i + 1 < n && line[i + 1] == ']'))) skip = true; // [=]
                if (op == "&&" && (before.Length == 0 || before.EndsWith('(') || before.EndsWith(','))) skip = true; // 右值引用参数
                if (op is "&&" && Regex.IsMatch(before, @"\b(auto|int|string|T|const\s+\w+)$")) skip = true;
                if (skip) { sb.Append(op); i += op.Length - 1; continue; }
                TrimTrailingSpace(sb);
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(op).Append(' ');
                i += op.Length - 1;
                while (i + 1 < n && line[i + 1] == ' ') i++;
                continue;
            }
            if ((c == '<' || c == '>') && !before_is_operator(sb))
            {
                TrimTrailingSpace(sb);
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(c).Append(' ');
                while (i + 1 < n && line[i + 1] == ' ') i++;
                continue;
            }
            if (c == ';' )
            {
                TrimTrailingSpace(sb);
                sb.Append(';');
                // for (a;b;c) 中分号后补空格
                if (i + 1 < n && line[i + 1] != ' ' && line[i + 1] != ')' && line[i + 1] != ';') sb.Append(' ');
                continue;
            }
            if (c == ' ')
            {
                if (sb.Length > 0 && sb[^1] == ' ') continue;
            }
            sb.Append(c);
        }
        return sb.ToString().TrimEnd();
    }

    static bool before_is_operator(StringBuilder sb) => sb.ToString().TrimEnd().EndsWith("operator");

    /// <summary>判断 '<' 是否是模板实参列表的开始：同一行内能找到匹配的 '>'，中间只有类型相关字符。</summary>
    static bool IsTemplateOpen(string line, int i, StringBuilder sb)
    {
        var b = sb.ToString().TrimEnd();
        if (b.Length == 0 || !(char.IsLetterOrDigit(b[^1]) || b[^1] == '_')) return false;
        if (i + 1 < line.Length && (line[i + 1] == '<' || line[i + 1] == '=')) return false;
        int depth = 0;
        for (int j = i + 1; j < line.Length; j++)
        {
            char c = line[j];
            if (c == '<') depth++;
            else if (c == '>') { if (depth == 0) return true; depth--; }
            else if (c == '&' && j + 1 < line.Length && line[j + 1] == '&') return false;
            else if (!(char.IsLetterOrDigit(c) || c is '_' or ':' or ',' or ' ' or '*' or '&')) return false;
        }
        return false;
    }

    static void TrimTrailingSpace(StringBuilder sb)
    {
        while (sb.Length > 0 && sb[^1] == ' ') sb.Length--;
    }
}
