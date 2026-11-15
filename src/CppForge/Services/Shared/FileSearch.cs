using System.IO;
using System.Text.RegularExpressions;
using CppForge.CodeModel;

namespace CppForge.Services;

public sealed record SearchHit(string File, int Line, int Column, int Length, string LineText)
{
    public string FileName => Path.GetFileName(File);
    public string Location => $"{FileName}:{Line}";
    public string Preview => LineText.Trim();
}

public sealed record TodoItem(string File, int Line, string Tag, string Text)
{
    public string FileName => Path.GetFileName(File);
    public string Location => $"{FileName}:{Line}";
}

/// <summary>在文件中查找（支持正则、区分大小写、全字匹配），以及 TODO 注释扫描。</summary>
public static class FileSearch
{
    public static Regex? Build(string pattern, bool regex, bool matchCase, bool wholeWord)
    {
        if (string.IsNullOrEmpty(pattern)) return null;
        var p = regex ? pattern : Regex.Escape(pattern);
        if (wholeWord) p = $@"(?<![\w]){p}(?![\w])";
        try { return new Regex(p, (matchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.Multiline, TimeSpan.FromSeconds(2)); }
        catch (ArgumentException) { return null; }
    }

    public static List<SearchHit> SearchText(string file, string text, Regex re, int max = 5000)
    {
        var hits = new List<SearchHit>();
        var lines = text.Split('\n');
        for (int i = 0; i < lines.Length && hits.Count < max; i++)
        {
            var l = lines[i].TrimEnd('\r');
            foreach (Match m in re.Matches(l))
            {
                if (m.Length == 0) continue;
                hits.Add(new SearchHit(file, i + 1, m.Index + 1, m.Length, l.Length > 300 ? l[..300] : l));
                if (hits.Count >= max) break;
            }
        }
        return hits;
    }

    static readonly Regex TodoRe = new(@"\b(TODO|FIXME|XXX|HACK|NOTE)\b[:：]?\s*(.*)", RegexOptions.Compiled);

    public static List<TodoItem> Todos(string file, string text)
    {
        var list = new List<TodoItem>();
        var comments = new List<CommentInfo>();
        CppLexer.Tokenize(text, comments);
        foreach (var c in comments)
        {
            var lines = c.Text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var m = TodoRe.Match(lines[i]);
                if (!m.Success) continue;
                var body = m.Groups[2].Value.Trim().TrimEnd('/').TrimEnd('*').Trim();
                list.Add(new TodoItem(file, c.Line + i, m.Groups[1].Value, body));
            }
        }
        return list;
    }

    public static readonly string[] DefaultMasks = { "*.c", "*.cpp", "*.cc", "*.cxx", "*.h", "*.hpp", "*.hh", "*.txt", "*.in", "*.md" };

    public static IEnumerable<string> EnumerateFiles(string folder, string masks)
    {
        var ms = masks.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (ms.Length == 0) ms = DefaultMasks;
        var stack = new Stack<string>();
        stack.Push(folder);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            string[] files = Array.Empty<string>(), dirs = Array.Empty<string>();
            try { files = Directory.GetFiles(d); dirs = Directory.GetDirectories(d); } catch { }
            foreach (var f in files)
            {
                var name = Path.GetFileName(f);
                if (ms.Any(m => Glob(name, m))) yield return f;
            }
            foreach (var sub in dirs)
            {
                var n = Path.GetFileName(sub);
                if (n is "bin" or "obj" or "build" or ".git" or ".vs" || n.StartsWith('.')) continue;
                stack.Push(sub);
            }
        }
    }

    static bool Glob(string name, string mask)
    {
        var re = "^" + Regex.Escape(mask).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        return Regex.IsMatch(name, re, RegexOptions.IgnoreCase);
    }
}
