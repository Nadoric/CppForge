using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using CppForge.Models;

namespace CppForge;

/// <summary>资源管理器树节点。</summary>
public sealed class FileNode : INotifyPropertyChanged
{
    public string Name { get; init; } = "";
    public string FullPath { get; init; } = "";
    public bool IsDirectory { get; init; }
    public bool IsProjectRoot { get; init; }
    public ObservableCollection<FileNode> Children { get; } = new();
    bool _expanded;
    public bool IsExpanded
    {
        get => _expanded;
        set { _expanded = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Glyph => IsProjectRoot ? "\uE8F4" : IsDirectory ? "\uE8B7" : Path.GetExtension(FullPath).ToLowerInvariant() switch
    {
        ".h" or ".hpp" or ".hh" => "\uE8A4",
        ".txt" or ".md" or ".in" or ".out" => "\uE8A5",
        _ when SourceKinds.IsCompilable(FullPath) => "\uE943",
        _ => "\uE7C3",
    };

    public Brush GlyphBrush
    {
        get
        {
            string key = IsProjectRoot ? "Accent" : IsDirectory ? "Msg.Warning" :
                SourceKinds.IsCompilable(FullPath) ? "Msg.Note" :
                Path.GetExtension(FullPath).ToLowerInvariant() is ".h" or ".hpp" ? "Msg.Ok" : "Fg.Dim";
            return Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;
        }
    }

    static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", ".git", ".vs", ".vscode", "node_modules", "build", "cmake-build-debug" };

    public static FileNode FromDirectory(string dir, int depth = 0)
    {
        var node = new FileNode { Name = Path.GetFileName(dir.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : dir, FullPath = dir, IsDirectory = true, IsExpanded = depth == 0 };
        if (depth > 6) return node;
        try
        {
            foreach (var d in Directory.GetDirectories(dir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(d);
                if (SkipDirs.Contains(name) || name.StartsWith('.')) continue;
                node.Children.Add(FromDirectory(d, depth + 1));
            }
            foreach (var f in Directory.GetFiles(dir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext is ".exe" or ".o" or ".obj" or ".dll") continue;
                node.Children.Add(new FileNode { Name = Path.GetFileName(f), FullPath = f });
                if (node.Children.Count > 3000) break;
            }
        }
        catch { }
        return node;
    }

    public static FileNode FromProject(CppProject p)
    {
        var root = new FileNode { Name = p.Name, FullPath = p.FilePath, IsDirectory = true, IsProjectRoot = true, IsExpanded = true };
        foreach (var f in p.Files.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            root.Children.Add(new FileNode { Name = f, FullPath = p.FullPath(f) });
        return root;
    }
}
