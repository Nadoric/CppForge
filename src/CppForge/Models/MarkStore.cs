using System.IO;
using System.Text.Json;

namespace CppForge.Models;

public sealed class BreakpointMark
{
    public int Line { get; set; }
    /// <summary>条件表达式，空表示无条件。</summary>
    public string Condition { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public sealed class FileMarks
{
    public List<BreakpointMark> Breakpoints { get; set; } = new();
    public List<int> Bookmarks { get; set; } = new();
}

/// <summary>断点（含条件）与书签，按文件保存在 %AppData%\CppForge\marks.json，未打开的文件也会参与调试。</summary>
public sealed class MarkStore
{
    public Dictionary<string, FileMarks> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    static string FilePath => Path.Combine(AppSettings.Folder, "marks.json");
    public static string? OverridePath { get; set; }

    public static MarkStore Load()
    {
        try
        {
            var p = OverridePath ?? FilePath;
            if (File.Exists(p))
            {
                var s = JsonSerializer.Deserialize<MarkStore>(File.ReadAllText(p));
                if (s != null)
                {
                    s.Files = new Dictionary<string, FileMarks>(s.Files, StringComparer.OrdinalIgnoreCase);
                    return s;
                }
            }
        }
        catch { }
        return new MarkStore();
    }

    public void Save()
    {
        try
        {
            var p = OverridePath ?? FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            foreach (var k in Files.Where(kv => kv.Value.Breakpoints.Count == 0 && kv.Value.Bookmarks.Count == 0).Select(kv => kv.Key).ToList())
                Files.Remove(k);
            File.WriteAllText(p, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public FileMarks For(string path)
    {
        path = Path.GetFullPath(path);
        if (!Files.TryGetValue(path, out var m)) Files[path] = m = new FileMarks();
        return m;
    }

    public FileMarks? Peek(string path) => Files.TryGetValue(Path.GetFullPath(path), out var m) ? m : null;

    /// <summary>全部断点（文件, 行, 条件），只包含仍然存在的文件。</summary>
    public IEnumerable<(string File, BreakpointMark Mark)> AllBreakpoints() =>
        Files.Where(kv => File.Exists(kv.Key)).SelectMany(kv => kv.Value.Breakpoints.Where(b => b.Enabled).Select(b => (kv.Key, b)));

    public IEnumerable<(string File, int Line)> AllBookmarks() =>
        Files.SelectMany(kv => kv.Value.Bookmarks.OrderBy(x => x).Select(l => (kv.Key, l)));
}
