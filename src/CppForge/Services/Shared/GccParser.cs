using System.IO;
using System.Text.RegularExpressions;

namespace CppForge.Services;

public enum ProblemKind { Error, Warning, Note }

public sealed class Problem
{
    public ProblemKind Kind { get; init; }
    public string File { get; init; } = "";
    public int Line { get; init; }
    public int Column { get; init; }
    public string Message { get; init; } = "";
    public string KindText => Kind switch { ProblemKind.Error => "错误", ProblemKind.Warning => "警告", _ => "提示" };
    public string Glyph => Kind switch { ProblemKind.Error => "\uEA39", ProblemKind.Warning => "\uE7BA", _ => "\uE946" };
    public string FileName => string.IsNullOrEmpty(File) ? "" : Path.GetFileName(File);
    public string Location => Line > 0 ? $"{FileName}:{Line}" + (Column > 0 ? $":{Column}" : "") : FileName;
}

public static class GccParser
{
    static readonly Regex Full = new(@"^(?<file>.+?):(?<line>\d+):(?<col>\d+):\s+(?<kind>fatal error|error|warning|note):\s+(?<msg>.*)$", RegexOptions.Compiled);
    static readonly Regex NoCol = new(@"^(?<file>.+?):(?<line>\d+):\s+(?<kind>fatal error|error|warning|note):\s+(?<msg>.*)$", RegexOptions.Compiled);
    static readonly Regex LdLine = new(@"^(?<file>.+?):(?<line>\d+):\s*(?<msg>(undefined reference|multiple definition).*)$", RegexOptions.Compiled);
    static readonly Regex LdText = new(@"^(?<file>.+?):\(\.[^)]*\):\s*(?<msg>.*)$", RegexOptions.Compiled);
    static readonly Regex Ld = new(@"(^|[\\/])(ld|collect2)(\.exe)?:\s*(error:\s*)?(?<msg>.*)$", RegexOptions.Compiled);

    public static Problem? Parse(string line) => Parse(line, null);

    /// <summary>baseDir：相对路径（例如 make 输出的 src/a.cpp）的基准目录。</summary>
    public static Problem? Parse(string line, string? baseDir)
    {
        _base = baseDir;
        if (string.IsNullOrWhiteSpace(line)) return null;
        var m = Full.Match(line);
        if (!m.Success) m = NoCol.Match(line);
        if (m.Success)
        {
            var kind = m.Groups["kind"].Value switch
            {
                "warning" => ProblemKind.Warning,
                "note" => ProblemKind.Note,
                _ => ProblemKind.Error,
            };
            int.TryParse(m.Groups["col"].Value, out var col);
            return new Problem
            {
                Kind = kind,
                File = NormalizePath(m.Groups["file"].Value),
                Line = int.Parse(m.Groups["line"].Value),
                Column = col,
                Message = m.Groups["msg"].Value,
            };
        }
        m = LdLine.Match(line);
        if (m.Success)
            return new Problem { Kind = ProblemKind.Error, File = NormalizePath(m.Groups["file"].Value), Line = int.Parse(m.Groups["line"].Value), Message = m.Groups["msg"].Value };
        m = LdText.Match(line);
        if (m.Success)
            return new Problem { Kind = ProblemKind.Error, File = "", Message = m.Groups["msg"].Value };
        m = Ld.Match(line);
        if (m.Success && !line.Contains("ld returned 1 exit status"))
            return new Problem { Kind = ProblemKind.Error, Message = m.Groups["msg"].Value };
        if (line.Contains("ld returned 1 exit status"))
            return new Problem { Kind = ProblemKind.Error, Message = "链接失败（ld returned 1 exit status）" };
        return null;
    }

    [ThreadStatic] static string? _base;

    static string NormalizePath(string p)
    {
        p = p.Trim();
        try { return string.IsNullOrEmpty(_base) || Path.IsPathRooted(p) ? Path.GetFullPath(p) : Path.GetFullPath(Path.Combine(_base, p)); } catch { return p; }
    }
}
