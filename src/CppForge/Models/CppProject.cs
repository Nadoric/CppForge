using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CppForge.Models;

public enum BuildSystem { Builtin, Makefile, CMake }

public sealed class SourceFileOptions
{
    /// <summary>是否参与编译和链接。</summary>
    public bool Compile { get; set; } = true;
    /// <summary>此文件附加的编译选项。</summary>
    public string Flags { get; set; } = "";
}

/// <summary>简单项目：一个文件夹 + 一个 .cfproj（JSON）+ 多个源文件。</summary>
public sealed class CppProject
{
    public string Name { get; set; } = "未命名项目";
    /// <summary>相对项目目录的源文件路径。</summary>
    public List<string> Files { get; set; } = new();
    public string OutputName { get; set; } = "";
    public string CompileFlags { get; set; } = "";
    public string LinkFlags { get; set; } = "";
    public string RunArguments { get; set; } = "";
    public string WorkingDirectory { get; set; } = "";
    public string IncludeDirs { get; set; } = "";

    public BuildSystem BuildSystem { get; set; } = BuildSystem.Builtin;
    /// <summary>使用的编译器配置名，空表示跟随全局当前配置。</summary>
    public string CompilerSet { get; set; } = "";
    /// <summary>覆盖 C++ 标准，空表示使用编译器配置。</summary>
    public string CppStandard { get; set; } = "";
    public string CStandard { get; set; } = "";
    public string OptimizeLevel { get; set; } = "";
    /// <summary>null 表示使用编译器配置。</summary>
    public bool? StaticLink { get; set; }
    public Dictionary<string, SourceFileOptions> FileOptions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore] public string FilePath { get; set; } = "";
    [JsonIgnore] public string Folder => Path.GetDirectoryName(FilePath) ?? "";

    public const string Extension = ".cfproj";
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static CppProject Load(string path)
    {
        var p = JsonSerializer.Deserialize<CppProject>(File.ReadAllText(path), Json) ?? new CppProject();
        p.FilePath = Path.GetFullPath(path);
        p.FileOptions = new Dictionary<string, SourceFileOptions>(p.FileOptions, StringComparer.OrdinalIgnoreCase);
        return p;
    }

    public void Save() => File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));

    public string FullPath(string rel) => Path.GetFullPath(Path.Combine(Folder, rel));

    public string Relative(string full) => Path.GetRelativePath(Folder, full);

    public bool Contains(string full) => Files.Any(f => string.Equals(FullPath(f), Path.GetFullPath(full), StringComparison.OrdinalIgnoreCase));

    public void Add(string full)
    {
        if (!Contains(full)) Files.Add(Relative(full));
    }

    public void Remove(string full)
    {
        var rel = Relative(full);
        Files.RemoveAll(f => string.Equals(FullPath(f), Path.GetFullPath(full), StringComparison.OrdinalIgnoreCase));
        FileOptions.Remove(rel);
    }

    /// <summary>单个文件的选项；路径分隔符 / 与 \ 视为相同。</summary>
    public SourceFileOptions OptionsFor(string full)
    {
        var rel = Relative(full);
        if (FileOptions.TryGetValue(rel, out var o)) return o;
        var norm = NormalizeRel(rel);
        foreach (var (k, v) in FileOptions)
            if (string.Equals(NormalizeRel(k), norm, StringComparison.OrdinalIgnoreCase)) return v;
        return new SourceFileOptions();
    }

    static string NormalizeRel(string r)
    {
        r = r.Replace('\\', '/');
        while (r.StartsWith("./")) r = r[2..];
        return r;
    }

    public string OutputBaseName => string.IsNullOrWhiteSpace(OutputName) ? Name : OutputName;

    public string ExePath(bool debug) => BuildSystem == BuildSystem.CMake
        ? Path.Combine(Folder, "build", debug ? "debug" : "release", OutputBaseName + ".exe")
        : Path.Combine(Folder, "bin", debug ? "debug" : "release", OutputBaseName + ".exe");

    public string RunDirectory => string.IsNullOrWhiteSpace(WorkingDirectory) ? Folder : Path.GetFullPath(Path.Combine(Folder, WorkingDirectory));

    public IEnumerable<string> SourceFiles => Files.Select(FullPath).Where(f => SourceKinds.IsCompilable(f) && OptionsFor(f).Compile);

    /// <summary>结合项目覆盖项得到实际使用的编译器配置。</summary>
    public CompilerSet Effective(CompilerSet baseSet)
    {
        var s = baseSet.Clone();
        if (!string.IsNullOrWhiteSpace(CppStandard)) s.CppStandard = CppStandard;
        if (!string.IsNullOrWhiteSpace(CStandard)) s.CStandard = CStandard;
        if (!string.IsNullOrWhiteSpace(OptimizeLevel)) s.OptimizeLevel = OptimizeLevel;
        if (StaticLink.HasValue) s.StaticLink = StaticLink.Value;
        if (!string.IsNullOrWhiteSpace(IncludeDirs)) s.IncludeDirs = (s.IncludeDirs + ";" + IncludeDirs).Trim(';');
        return s;
    }
}

public static class SourceKinds
{
    static readonly string[] Cpp = { ".cpp", ".cc", ".cxx", ".c++" };
    public static bool IsC(string path) => Path.GetExtension(path).Equals(".c", StringComparison.OrdinalIgnoreCase);
    public static bool IsCpp(string path) => Cpp.Contains(Path.GetExtension(path).ToLowerInvariant());
    public static bool IsCompilable(string path) => IsC(path) || IsCpp(path);
    public static bool IsHeader(string path) => Path.GetExtension(path).ToLowerInvariant() is ".h" or ".hpp" or ".hh" or ".hxx" or ".inl";
    public static bool IsSourceOrHeader(string path) => IsCompilable(path) || IsHeader(path);
}
