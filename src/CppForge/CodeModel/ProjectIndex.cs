namespace CppForge.CodeModel;

/// <summary>所有已解析文件的符号索引。</summary>
public sealed class ProjectIndex
{
    readonly Dictionary<string, FileIndex> _files = new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, List<Symbol>>? _byName;
    readonly object _gate = new();
    public int Version { get; private set; }

    public void Update(FileIndex fi)
    {
        lock (_gate) { _files[fi.Path] = fi; _byName = null; Version++; }
    }

    public void Remove(string path)
    {
        lock (_gate) { if (_files.Remove(path)) { _byName = null; Version++; } }
    }

    public void Clear()
    {
        lock (_gate) { _files.Clear(); _byName = null; Version++; }
    }

    public FileIndex? Get(string path)
    {
        lock (_gate) return _files.TryGetValue(path, out var f) ? f : null;
    }

    public List<FileIndex> Files
    {
        get { lock (_gate) return _files.Values.ToList(); }
    }

    public List<Symbol> ByName(string name)
    {
        lock (_gate)
        {
            if (_byName == null)
            {
                _byName = new Dictionary<string, List<Symbol>>();
                foreach (var f in _files.Values)
                    foreach (var s in f.All())
                    {
                        if (!_byName.TryGetValue(s.Name, out var l)) _byName[s.Name] = l = new List<Symbol>();
                        l.Add(s);
                    }
            }
            return _byName.TryGetValue(name, out var r) ? r : new List<Symbol>();
        }
    }

    /// <summary>所有“全局可见”的符号：顶层或命名空间内的符号（不含类成员）。</summary>
    public IEnumerable<Symbol> GlobalSymbols()
    {
        foreach (var f in Files)
            foreach (var s in f.All())
            {
                if (s.Parent == null || s.Parent.Kind == SymKind.Namespace) yield return s;
                else if (s.Kind == SymKind.EnumValue && s.Parent is { Kind: SymKind.Enum } en && (en.Parent == null || en.Parent.Kind == SymKind.Namespace)) yield return s;
            }
    }
}
