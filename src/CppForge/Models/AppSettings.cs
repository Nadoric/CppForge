using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CppForge.Models;

/// <summary>一套编译器配置（类似小熊猫 C++ 的“编译器配置集”）。</summary>
public sealed class CompilerSet
{
    public string Name { get; set; } = "MinGW GCC";
    /// <summary>包含 g++.exe 的 bin 目录；留空表示自动检测。</summary>
    public string BinDir { get; set; } = "";
    public string CppStandard { get; set; } = "c++17";
    public string CStandard { get; set; } = "c11";
    public string OptimizeLevel { get; set; } = "-O2";
    public bool EnableWarnings { get; set; } = true;
    public bool StaticLink { get; set; } = true;
    /// <summary>此配置本身即为调试配置（-g3 -O0）。</summary>
    public bool DebugInfo { get; set; }
    public string ExtraCompileFlags { get; set; } = "";
    public string ExtraLinkFlags { get; set; } = "";
    public string IncludeDirs { get; set; } = "";
    public string LibDirs { get; set; } = "";

    public CompilerSet Clone() => (CompilerSet)MemberwiseClone();
}

public sealed class CodeSnippet
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>片段正文，$0 表示补全后的光标位置。</summary>
    public string Body { get; set; } = "";
}

/// <summary>应用设置，保存在 %AppData%\CppForge\settings.json。</summary>
public sealed class AppSettings
{
    // ---- 编译器 ----
    public List<CompilerSet> CompilerSets { get; set; } = new();
    public int CurrentSet { get; set; }
    public bool SaveBeforeCompile { get; set; } = true;
    public string CMakePath { get; set; } = "";
    public string AStylePath { get; set; } = "";

    // 旧版本字段（仅用于迁移）
    [JsonPropertyName("CompilerDir")] public string? LegacyCompilerDir { get; set; }
    [JsonPropertyName("CppStandard")] public string? LegacyCppStandard { get; set; }
    [JsonPropertyName("OptimizeLevel")] public string? LegacyOptimizeLevel { get; set; }
    [JsonPropertyName("StaticLink")] public bool? LegacyStaticLink { get; set; }
    [JsonPropertyName("ExtraCompileFlags")] public string? LegacyExtraCompile { get; set; }
    [JsonPropertyName("ExtraLinkFlags")] public string? LegacyExtraLink { get; set; }

    // ---- 编辑器 ----
    public string FontFamily { get; set; } = "Cascadia Mono, Consolas, Microsoft YaHei UI";
    public double FontSize { get; set; } = 16;
    public string Theme { get; set; } = "Dark";
    public int TabSize { get; set; } = 4;
    public bool UseSpaces { get; set; } = true;
    public bool WordWrap { get; set; }
    public bool ShowWhitespace { get; set; }

    // ---- 代码智能 ----
    public bool AutoComplete { get; set; } = true;
    public bool MemberCompletion { get; set; } = true;
    public bool ParameterTips { get; set; } = true;
    public bool HoverInfo { get; set; } = true;
    public bool CtrlClickNavigate { get; set; } = true;

    // ---- 代码模板 ----
    public List<CodeSnippet> Snippets { get; set; } = new();
    public string NewFileTemplate { get; set; } = DefaultNewFileTemplate;

    // ---- 格式化 ----
    public string FormatStyle { get; set; } = "java";
    public bool FormatPadOperators { get; set; } = true;

    // ---- 调试 ----
    public bool DebugHoverEval { get; set; } = true;
    public bool DebugShowCpuOnSignal { get; set; } = true;

    // ---- 窗口与历史 ----
    public List<string> RecentFiles { get; set; } = new();
    public List<string> RecentProjects { get; set; } = new();
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 800;
    public bool WindowMaximized { get; set; }
    public List<string> Watches { get; set; } = new();

    public const string DefaultNewFileTemplate = "#include <iostream>\nusing namespace std;\n\nint main()\n{\n    $0\n    return 0;\n}\n";

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CppForge");
    static string FilePath => Path.Combine(Folder, "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    [JsonIgnore]
    public CompilerSet Set
    {
        get
        {
            EnsureSets();
            return CompilerSets[Math.Clamp(CurrentSet, 0, CompilerSets.Count - 1)];
        }
    }

    public const string ReleaseSetName = "MinGW GCC Release";
    public const string DebugSetName = "MinGW GCC Debug";

    /// <summary>旧版默认配置名（发布版 / 调试版）映射到新名称。</summary>
    public static string MigrateSetName(string? name) => name switch
    {
        "MinGW GCC 发布版" => ReleaseSetName,
        "MinGW GCC 调试版" => DebugSetName,
        _ => name ?? "",
    };

    public CompilerSet? FindSet(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var n = MigrateSetName(name);
        return CompilerSets.FirstOrDefault(s => s.Name == n) ?? CompilerSets.FirstOrDefault(s => s.Name == name);
    }

    public void EnsureSets()
    {
        foreach (var cs in CompilerSets)
        {
            var n = MigrateSetName(cs.Name);
            if (n != cs.Name && CompilerSets.All(o => o.Name != n)) cs.Name = n;
        }
        if (CompilerSets.Count == 0)
        {
            var rel = new CompilerSet
            {
                Name = ReleaseSetName,
                BinDir = LegacyCompilerDir ?? "",
                CppStandard = LegacyCppStandard ?? "c++17",
                OptimizeLevel = LegacyOptimizeLevel ?? "-O2",
                StaticLink = LegacyStaticLink ?? true,
                ExtraCompileFlags = LegacyExtraCompile ?? "",
                ExtraLinkFlags = LegacyExtraLink ?? "",
            };
            var dbg = rel.Clone();
            dbg.Name = DebugSetName;
            dbg.DebugInfo = true;
            dbg.OptimizeLevel = "-O0";
            dbg.StaticLink = false;
            CompilerSets.Add(rel);
            CompilerSets.Add(dbg);
            CurrentSet = 0;
        }
        LegacyCompilerDir = null; LegacyCppStandard = null; LegacyOptimizeLevel = null; LegacyStaticLink = null; LegacyExtraCompile = null; LegacyExtraLink = null;
        if (Snippets.Count == 0) Snippets.AddRange(DefaultSnippets());
        CurrentSet = Math.Clamp(CurrentSet, 0, CompilerSets.Count - 1);
    }

    public static List<CodeSnippet> DefaultSnippets() => new()
    {
        new() { Name = "main", Description = "main 函数", Body = "int main()\n{\n    $0\n    return 0;\n}" },
        new() { Name = "fori", Description = "for 循环 (下标)", Body = "for (int i = 0; i < $0; i++) {\n    \n}" },
        new() { Name = "forr", Description = "范围 for 循环", Body = "for (auto &x : $0) {\n    \n}" },
        new() { Name = "whilel", Description = "while 循环", Body = "while ($0) {\n    \n}" },
        new() { Name = "ifel", Description = "if / else", Body = "if ($0) {\n    \n} else {\n    \n}" },
        new() { Name = "incl", Description = "万能头 + using namespace std", Body = "#include <bits/stdc++.h>\nusing namespace std;\n$0" },
        new() { Name = "structd", Description = "结构体定义", Body = "struct $0 {\n    \n};" },
        new() { Name = "classd", Description = "类定义", Body = "class $0 {\npublic:\n    \nprivate:\n    \n};" },
        new() { Name = "fastio", Description = "关闭同步加速 cin/cout", Body = "ios::sync_with_stdio(false);\ncin.tie(nullptr);\n$0" },
        new() { Name = "freop", Description = "文件重定向", Body = "freopen(\"$0.in\", \"r\", stdin);\nfreopen(\".out\", \"w\", stdout);" },
        new() { Name = "acm", Description = "竞赛模板", Body = "#include <bits/stdc++.h>\nusing namespace std;\ntypedef long long ll;\n\nint main()\n{\n    ios::sync_with_stdio(false);\n    cin.tie(nullptr);\n    $0\n    return 0;\n}" },
    };

    public static AppSettings Load()
    {
        AppSettings s;
        try
        {
            s = File.Exists(FilePath) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings() : new AppSettings();
        }
        catch { s = new AppSettings(); }
        s.EnsureSets();
        return s;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch { }
    }

    public void PushRecent(List<string> list, string path)
    {
        list.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, path);
        if (list.Count > 12) list.RemoveRange(12, list.Count - 12);
    }

    public AppSettings Clone()
    {
        var c = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, Json))!;
        c.EnsureSets();
        return c;
    }
}
