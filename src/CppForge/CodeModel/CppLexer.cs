namespace CppForge.CodeModel;

public enum TokKind { Ident, Number, String, Char, Punct, Preproc }

public readonly record struct Token(TokKind Kind, string Text, int Offset, int Line)
{
    public int End => Offset + Text.Length;
    public bool Is(string s) => Text == s && Kind != TokKind.String && Kind != TokKind.Char;
    public override string ToString() => Text;
}

public sealed class CommentInfo
{
    public int Line { get; init; }
    public int Offset { get; init; }
    public int Length { get; init; }
    public string Text { get; init; } = "";
}

/// <summary>C/C++ 词法分析：跳过注释，预处理指令整行作为一个记号。</summary>
public static class CppLexer
{
    static readonly string[] Puncts3 = { "->*", "...", "<<=", "<=>" };
    static readonly string[] Puncts2 = { "::", "->", "++", "--", "<<", "==", "!=", "<=", ">=", "&&", "||", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "##", ".*" };

    public static bool IsIdentStart(char c) => char.IsLetter(c) || c == '_' || c > 0x7F;
    public static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c > 0x7F;

    public static List<Token> Tokenize(string text, List<CommentInfo>? comments = null, int start = 0, int end = -1)
    {
        if (end < 0 || end > text.Length) end = text.Length;
        var list = new List<Token>(Math.Max(16, (end - start) / 4));
        int i = start, line = 1;
        for (int k = 0; k < start && k < text.Length; k++) if (text[k] == '\n') line++;
        bool lineStart = true;
        while (i < end)
        {
            char c = text[i];
            if (c == '\n') { line++; i++; lineStart = true; continue; }
            if (c == ' ' || c == '\t' || c == '\r' || c == '\f' || c == '\v') { i++; continue; }
            if (c == '\\' && i + 1 < end && (text[i + 1] == '\n' || text[i + 1] == '\r')) { i++; continue; }
            if (c == '/' && i + 1 < end && text[i + 1] == '/')
            {
                int s = i;
                while (i < end && text[i] != '\n') i++;
                comments?.Add(new CommentInfo { Line = line, Offset = s, Length = i - s, Text = text[s..i] });
                continue;
            }
            if (c == '/' && i + 1 < end && text[i + 1] == '*')
            {
                int s = i, sl = line;
                i += 2;
                while (i < end && !(text[i] == '*' && i + 1 < end && text[i + 1] == '/')) { if (text[i] == '\n') line++; i++; }
                i = Math.Min(end, i + 2);
                comments?.Add(new CommentInfo { Line = sl, Offset = s, Length = i - s, Text = text[s..i] });
                continue;
            }
            if (c == '#' && lineStart)
            {
                int s = i, sl = line;
                var sb = new System.Text.StringBuilder();
                i++;
                while (i < end && text[i] != '\n')
                {
                    if (text[i] == '\\' && i + 1 < end && (text[i + 1] == '\n' || text[i + 1] == '\r'))
                    {
                        i++;
                        if (i < end && text[i] == '\r') i++;
                        if (i < end && text[i] == '\n') { i++; line++; }
                        sb.Append(' ');
                        continue;
                    }
                    if (text[i] == '/' && i + 1 < end && text[i + 1] == '/')
                    {
                        int cs = i;
                        while (i < end && text[i] != '\n') i++;
                        comments?.Add(new CommentInfo { Line = line, Offset = cs, Length = i - cs, Text = text[cs..i] });
                        break;
                    }
                    if (text[i] == '/' && i + 1 < end && text[i + 1] == '*')
                    {
                        int cs = i, cl = line;
                        i += 2;
                        while (i < end && !(text[i] == '*' && i + 1 < end && text[i + 1] == '/')) { if (text[i] == '\n') line++; i++; }
                        i = Math.Min(end, i + 2);
                        comments?.Add(new CommentInfo { Line = cl, Offset = cs, Length = i - cs, Text = text[cs..i] });
                        sb.Append(' ');
                        continue;
                    }
                    sb.Append(text[i]);
                    i++;
                }
                list.Add(new Token(TokKind.Preproc, sb.ToString().Trim(), s, sl));
                continue;
            }
            lineStart = false;
            if (IsIdentStart(c))
            {
                int s = i;
                while (i < end && IsIdentChar(text[i])) i++;
                var word = text[s..i];
                // 字符串前缀 / 原始字符串
                if (i < end && (text[i] == '"' || text[i] == '\'') && word is "u8" or "u" or "U" or "L" or "R" or "u8R" or "uR" or "UR" or "LR")
                {
                    if (word.EndsWith('R') && text[i] == '"')
                    {
                        int q = i + 1;
                        int paren = text.IndexOf('(', q);
                        if (paren > 0 && paren - q <= 16)
                        {
                            var delim = ")" + text[q..paren] + "\"";
                            int close = text.IndexOf(delim, paren + 1, StringComparison.Ordinal);
                            int stop = close < 0 ? end : Math.Min(end, close + delim.Length);
                            for (int k = s; k < stop; k++) if (text[k] == '\n') line++;
                            list.Add(new Token(TokKind.String, text[s..stop], s, line));
                            i = stop;
                            continue;
                        }
                    }
                    char q2 = text[i];
                    i = SkipQuoted(text, i, end, q2);
                    list.Add(new Token(q2 == '"' ? TokKind.String : TokKind.Char, text[s..i], s, line));
                    continue;
                }
                list.Add(new Token(TokKind.Ident, word, s, line));
                continue;
            }
            if (char.IsDigit(c) || (c == '.' && i + 1 < end && char.IsDigit(text[i + 1])))
            {
                int s = i;
                i++;
                while (i < end)
                {
                    char d = text[i];
                    if (char.IsLetterOrDigit(d) || d == '.' || d == '_' || (d == '\'' && i + 1 < end && char.IsLetterOrDigit(text[i + 1]))) i++;
                    else if ((d == '+' || d == '-') && (text[i - 1] is 'e' or 'E' or 'p' or 'P') && !text[s..i].StartsWith("0x", StringComparison.OrdinalIgnoreCase)) i++;
                    else break;
                }
                list.Add(new Token(TokKind.Number, text[s..i], s, line));
                continue;
            }
            if (c == '"' || c == '\'')
            {
                int s = i;
                i = SkipQuoted(text, i, end, c);
                list.Add(new Token(c == '"' ? TokKind.String : TokKind.Char, text[s..i], s, line));
                continue;
            }
            string? p = null;
            foreach (var p3 in Puncts3) if (string.CompareOrdinal(text, i, p3, 0, 3) == 0 && i + 3 <= end) { p = p3; break; }
            if (p == null) foreach (var p2 in Puncts2) if (i + 2 <= end && string.CompareOrdinal(text, i, p2, 0, 2) == 0) { p = p2; break; }
            p ??= c.ToString();
            list.Add(new Token(TokKind.Punct, p, i, line));
            i += p.Length;
        }
        return list;
    }

    static int SkipQuoted(string text, int i, int end, char q)
    {
        i++;
        while (i < end && text[i] != q && text[i] != '\n')
        {
            if (text[i] == '\\') i++;
            i++;
        }
        return Math.Min(end, i + 1);
    }

    /// <summary>offset 处是否位于注释或字符串/字符字面量中。</summary>
    public static bool IsInCommentOrString(string text, int offset)
    {
        int i = 0, n = Math.Min(offset, text.Length);
        while (i < n)
        {
            char c = text[i];
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                int e = text.IndexOf('\n', i);
                if (e < 0 || e >= offset) return true;
                i = e + 1;
            }
            else if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                int e = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (e < 0 || e + 2 > offset) return true;
                i = e + 2;
            }
            else if (c == '"' || c == '\'')
            {
                if (c == '\'' && i > 0 && char.IsLetterOrDigit(text[i - 1]) && i + 1 < text.Length && char.IsLetterOrDigit(text[i + 1])) { i++; continue; }
                int e = SkipQuoted(text, i, text.Length, c);
                if (e > offset || (e == offset && text[e - 1] != c)) return true;
                i = e;
            }
            else i++;
        }
        return false;
    }
}
