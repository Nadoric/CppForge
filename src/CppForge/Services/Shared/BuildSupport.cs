using System.IO;
using System.Text;
using CppForge.Models;

namespace CppForge.Services;

/// <summary>编译选项拼装（不依赖 WPF，可单元测试）。</summary>
public static class BuildFlags
{
    static string Q(string p) => "\"" + p + "\"";

    public static IEnumerable<string> SplitDirs(string dirs) =>
        (dirs ?? "").Split(new[] { ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(d => d.Length > 0);

    /// <summary>编译选项（不含源文件/输出）。Debug 固定 -g3 -O0。</summary>
    public static string Compile(CompilerSet s, bool debug, bool isC, string extra = "")
    {
        var sb = new StringBuilder();
        sb.Append(isC ? $"-std={s.CStandard} " : $"-std={s.CppStandard} ");
        sb.Append(debug || s.DebugInfo ? "-g3 -O0 " : s.OptimizeLevel + " ");
        if (s.EnableWarnings) sb.Append("-Wall -Wextra ");
        sb.Append("-fdiagnostics-color=never ");
        foreach (var d in SplitDirs(s.IncludeDirs)) sb.Append("-I").Append(Q(d)).Append(' ');
        if (!string.IsNullOrWhiteSpace(s.ExtraCompileFlags)) sb.Append(s.ExtraCompileFlags.Trim()).Append(' ');
        if (!string.IsNullOrWhiteSpace(extra)) sb.Append(extra.Trim()).Append(' ');
        return sb.ToString().TrimEnd();
    }

    /// <summary>链接选项。Debug 不静态链接：静态 libstdc++ 没有行号信息，gdb 单步会落入库函数。</summary>
    public static string Link(CompilerSet s, bool debug, string extra = "")
    {
        var sb = new StringBuilder();
        if (debug || s.DebugInfo) sb.Append(" -g");
        else if (s.StaticLink) sb.Append(" -static");
        foreach (var d in SplitDirs(s.LibDirs)) sb.Append(" -L").Append(Q(d));
        if (!string.IsNullOrWhiteSpace(s.ExtraLinkFlags)) sb.Append(' ').Append(s.ExtraLinkFlags.Trim());
        if (!string.IsNullOrWhiteSpace(extra)) sb.Append(' ').Append(extra.Trim());
        return sb.ToString().Trim();
    }

    /// <summary>单文件 Debug exe 放到临时目录，避免和 Release（F10 运行的那个）互相覆盖。</summary>
    public static string SingleExePath(string source, bool debug)
    {
        if (!debug) return Path.ChangeExtension(source, ".exe");
        var full = Path.GetFullPath(source).ToLowerInvariant();
        uint h = 2166136261;
        foreach (var ch in full) { h ^= ch; h *= 16777619; }
        var dir = Path.Combine(Path.GetTempPath(), "CppForge", "debug");
        return Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(source)}_{h:x8}.exe");
    }
}

/// <summary>增量编译：解析 gcc -MMD 生成的 .d 依赖文件，判断目标文件是否过期。</summary>
public static class DepFile
{
    /// <summary>返回第一条规则的依赖列表（含源文件本身）。</summary>
    public static List<string> Parse(string text)
    {
        var joined = text.Replace("\\\r\n", " ").Replace("\\\n", " ");
        var first = joined.Split('\n').Select(l => l.TrimEnd('\r')).FirstOrDefault(l => l.Trim().Length > 0) ?? "";
        // 找到目标与依赖之间的冒号（排除盘符 C:/ 或 C:\）
        int colon = -1;
        for (int i = 0; i < first.Length; i++)
        {
            if (first[i] != ':') continue;
            bool drive = i >= 1 && char.IsLetter(first[i - 1]) && (i == 1 || first[i - 2] == ' ') && i + 1 < first.Length && (first[i + 1] == '/' || first[i + 1] == '\\');
            if (drive) continue;
            colon = i;
            break;
        }
        var deps = new List<string>();
        if (colon < 0) return deps;
        var rest = first[(colon + 1)..];
        var cur = new StringBuilder();
        for (int i = 0; i < rest.Length; i++)
        {
            char c = rest[i];
            if (c == '\\' && i + 1 < rest.Length && rest[i + 1] == ' ') { cur.Append(' '); i++; continue; }
            if (c == '$' && i + 1 < rest.Length && rest[i + 1] == '$') { cur.Append('$'); i++; continue; }
            if (char.IsWhiteSpace(c))
            {
                if (cur.Length > 0) { deps.Add(cur.ToString()); cur.Clear(); }
                continue;
            }
            cur.Append(c);
        }
        if (cur.Length > 0) deps.Add(cur.ToString());
        return deps;
    }

    /// <summary>判断 obj 是否需要重新编译。reason 给出原因（用于日志）。</summary>
    public static bool NeedsRebuild(string obj, string source, string depFile, string signatureFile, string signature, string baseDir, out string reason)
    {
        if (!File.Exists(obj)) { reason = "目标文件不存在"; return true; }
        if (!File.Exists(signatureFile) || File.ReadAllText(signatureFile) != signature) { reason = "编译选项已改变"; return true; }
        var objTime = File.GetLastWriteTimeUtc(obj);
        if (!File.Exists(depFile))
        {
            reason = "缺少依赖文件";
            return true;
        }
        List<string> deps;
        try { deps = Parse(File.ReadAllText(depFile)); }
        catch { reason = "依赖文件无法读取"; return true; }
        if (!deps.Any()) deps.Add(source);
        foreach (var d in deps)
        {
            string full;
            try { full = Path.GetFullPath(Path.Combine(baseDir, d)); } catch { continue; }
            if (!File.Exists(full)) { reason = $"依赖 {Path.GetFileName(d)} 已不存在"; return true; }
            if (File.GetLastWriteTimeUtc(full) > objTime) { reason = $"{Path.GetFileName(d)} 已修改"; return true; }
        }
        reason = "";
        return false;
    }

    /// <summary>把项目相对路径转成 obj 目录下唯一的文件名。</summary>
    public static string ObjName(string relative)
    {
        var s = relative.Replace("..", "up").Replace('\\', '_').Replace('/', '_').Replace(':', '_').Replace(' ', '_');
        return Path.ChangeExtension(s, ".o");
    }
}

/// <summary>生成 Makefile.win 和 CMakeLists.txt。</summary>
public static class ProjectFileGenerator
{
    static string Rel(CppProject p, string full) => p.Relative(full).Replace('\\', '/');
    static string MakeEscape(string s) => s.Replace(" ", "\\ ");

    public const string MakefileName = "Makefile.win";

    public static string Makefile(CppProject p, CompilerSet set)
    {
        var s = p.Effective(set);
        var sources = p.SourceFiles.ToList();
        bool allC = sources.Count > 0 && sources.All(SourceKinds.IsC);
        var sb = new StringBuilder();
        sb.AppendLine("# 由 铸码 C++ 生成，可用 mingw32-make -f Makefile.win [MODE=debug] 编译");
        sb.AppendLine("# 修改项目设置后会重新生成，请不要手工编辑此文件");
        sb.AppendLine();
        sb.AppendLine("MODE ?= release");
        sb.AppendLine("CC = gcc");
        sb.AppendLine("CXX = g++");
        var common = new StringBuilder();
        if (s.EnableWarnings) common.Append("-Wall -Wextra ");
        common.Append("-fdiagnostics-color=never ");
        foreach (var d in BuildFlags.SplitDirs(s.IncludeDirs)) common.Append($"-I\"{d}\" ");
        if (!string.IsNullOrWhiteSpace(s.ExtraCompileFlags)) common.Append(s.ExtraCompileFlags.Trim()).Append(' ');
        if (!string.IsNullOrWhiteSpace(p.CompileFlags)) common.Append(p.CompileFlags.Trim()).Append(' ');
        sb.AppendLine("ifeq ($(MODE),debug)");
        sb.AppendLine("  OPTFLAGS = -g3 -O0");
        sb.AppendLine("  LINKMODE = -g");
        sb.AppendLine("else");
        sb.AppendLine($"  OPTFLAGS = {(s.DebugInfo ? "-g3 -O0" : s.OptimizeLevel)}");
        sb.AppendLine($"  LINKMODE = {(s.DebugInfo ? "-g" : s.StaticLink ? "-static" : "")}");
        sb.AppendLine("endif");
        sb.AppendLine($"CFLAGS = -std={s.CStandard} $(OPTFLAGS) {common.ToString().TrimEnd()}");
        sb.AppendLine($"CXXFLAGS = -std={s.CppStandard} $(OPTFLAGS) {common.ToString().TrimEnd()}");
        var libs = new StringBuilder();
        foreach (var d in BuildFlags.SplitDirs(s.LibDirs)) libs.Append($"-L\"{d}\" ");
        if (!string.IsNullOrWhiteSpace(s.ExtraLinkFlags)) libs.Append(s.ExtraLinkFlags.Trim()).Append(' ');
        if (!string.IsNullOrWhiteSpace(p.LinkFlags)) libs.Append(p.LinkFlags.Trim());
        sb.AppendLine($"LDFLAGS = $(LINKMODE) {libs.ToString().Trim()}".TrimEnd());
        sb.AppendLine("OBJDIR = obj/$(MODE)");
        sb.AppendLine("BINDIR = bin/$(MODE)");
        sb.AppendLine($"BIN = $(BINDIR)/{MakeEscape(p.OutputBaseName)}.exe");
        var objs = sources.Select(f => "$(OBJDIR)/" + DepFile.ObjName(p.Relative(f))).ToList();
        sb.AppendLine("OBJS = " + string.Join(" ", objs));
        sb.AppendLine();
        sb.AppendLine(".PHONY: all clean");
        sb.AppendLine("all: $(BIN)");
        sb.AppendLine();
        sb.AppendLine("$(BIN): $(OBJS)");
        sb.AppendLine($"\t$({(allC ? "CC" : "CXX")}) $(OBJS) -o $(BIN) $(LDFLAGS)");
        sb.AppendLine();
        for (int i = 0; i < sources.Count; i++)
        {
            var src = sources[i];
            var rel = MakeEscape(Rel(p, src));
            var fo = p.OptionsFor(src);
            bool c = SourceKinds.IsC(src);
            sb.AppendLine($"{objs[i]}: {rel}");
            sb.AppendLine($"\t$({(c ? "CC" : "CXX")}) -c \"{Rel(p, src)}\" -o $@ $({(c ? "CFLAGS" : "CXXFLAGS")}){(string.IsNullOrWhiteSpace(fo.Flags) ? "" : " " + fo.Flags.Trim())} -MMD -MP");
            sb.AppendLine();
        }
        sb.AppendLine("-include $(OBJS:.o=.d)");
        sb.AppendLine();
        sb.AppendLine("clean:");
        sb.AppendLine("\t-$(RM) $(OBJS) $(OBJS:.o=.d) $(BIN)");
        return sb.ToString().Replace("\r\n", "\n");
    }

    static string CppStdNumber(string std, out bool ext)
    {
        ext = std.StartsWith("gnu");
        var n = new string(std.SkipWhile(c => !char.IsDigit(c)).ToArray()).TrimStart('+');
        return n switch { "2a" => "20", "2b" => "23", "1z" => "17", "1y" => "14", "0x" => "11", "03" => "98", _ => n };
    }

    static string CStdNumber(string std, out bool ext)
    {
        ext = std.StartsWith("gnu");
        var n = new string(std.SkipWhile(c => !char.IsDigit(c)).ToArray());
        return n switch { "89" or "90" => "90", "2x" => "23", "18" => "17", _ => n };
    }

    static string CMakeQuote(string s) => "\"" + s.Replace("\\", "/").Replace("\"", "\\\"") + "\"";

    public static string CMakeLists(CppProject p, CompilerSet set)
    {
        var s = p.Effective(set);
        var sources = p.SourceFiles.ToList();
        var target = string.Concat(p.OutputBaseName.Select(ch => char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_'));
        if (target.Length == 0) target = "app";
        bool anyC = sources.Any(SourceKinds.IsC);
        var sb = new StringBuilder();
        sb.AppendLine("# 由 铸码 C++ 生成（项目 → 项目选项 → 构建方式：CMake）");
        sb.AppendLine("cmake_minimum_required(VERSION 3.15)");
        sb.AppendLine($"project({target} LANGUAGES {(anyC ? "C CXX" : "CXX")})");
        sb.AppendLine();
        var cxx = CppStdNumber(s.CppStandard, out var cxxExt);
        sb.AppendLine($"set(CMAKE_CXX_STANDARD {cxx})");
        sb.AppendLine("set(CMAKE_CXX_STANDARD_REQUIRED ON)");
        sb.AppendLine($"set(CMAKE_CXX_EXTENSIONS {(cxxExt ? "ON" : "OFF")})");
        if (anyC)
        {
            var c = CStdNumber(s.CStandard, out var cExt);
            sb.AppendLine($"set(CMAKE_C_STANDARD {c})");
            sb.AppendLine($"set(CMAKE_C_EXTENSIONS {(cExt ? "ON" : "OFF")})");
        }
        sb.AppendLine("if(NOT CMAKE_BUILD_TYPE)");
        sb.AppendLine("  set(CMAKE_BUILD_TYPE Release)");
        sb.AppendLine("endif()");
        sb.AppendLine("set(CMAKE_CXX_FLAGS_DEBUG \"-g3 -O0\")");
        sb.AppendLine($"set(CMAKE_CXX_FLAGS_RELEASE \"{s.OptimizeLevel}\")");
        if (anyC)
        {
            sb.AppendLine("set(CMAKE_C_FLAGS_DEBUG \"-g3 -O0\")");
            sb.AppendLine($"set(CMAKE_C_FLAGS_RELEASE \"{s.OptimizeLevel}\")");
        }
        sb.AppendLine();
        sb.AppendLine($"add_executable({target}");
        foreach (var f in sources) sb.AppendLine("    " + CMakeQuote(p.Relative(f)));
        sb.AppendLine(")");
        sb.AppendLine($"set_target_properties({target} PROPERTIES OUTPUT_NAME {CMakeQuote(p.OutputBaseName)} RUNTIME_OUTPUT_DIRECTORY \"${{CMAKE_BINARY_DIR}}\")");
        var opts = new List<string>();
        if (s.EnableWarnings) { opts.Add("-Wall"); opts.Add("-Wextra"); }
        opts.Add("-fdiagnostics-color=never");
        opts.AddRange(SplitArgs(s.ExtraCompileFlags));
        opts.AddRange(SplitArgs(p.CompileFlags));
        sb.AppendLine($"target_compile_options({target} PRIVATE {string.Join(" ", opts.Select(CMakeQuote))})");
        var inc = BuildFlags.SplitDirs(s.IncludeDirs).ToList();
        if (inc.Count > 0) sb.AppendLine($"target_include_directories({target} PRIVATE {string.Join(" ", inc.Select(CMakeQuote))})");
        var libDirs = BuildFlags.SplitDirs(s.LibDirs).ToList();
        if (libDirs.Count > 0) sb.AppendLine($"target_link_directories({target} PRIVATE {string.Join(" ", libDirs.Select(CMakeQuote))})");
        var link = SplitArgs(s.ExtraLinkFlags).Concat(SplitArgs(p.LinkFlags)).ToList();
        if (link.Count > 0) sb.AppendLine($"target_link_options({target} PRIVATE {string.Join(" ", link.Select(CMakeQuote))})");
        if (s.StaticLink && !s.DebugInfo)
        {
            sb.AppendLine("if(NOT CMAKE_BUILD_TYPE STREQUAL \"Debug\")");
            sb.AppendLine($"  target_link_options({target} PRIVATE -static)");
            sb.AppendLine("endif()");
        }
        foreach (var f in sources)
        {
            var fo = p.OptionsFor(f);
            if (!string.IsNullOrWhiteSpace(fo.Flags))
                sb.AppendLine($"set_source_files_properties({CMakeQuote(p.Relative(f))} PROPERTIES COMPILE_OPTIONS {CMakeQuote(string.Join(";", SplitArgs(fo.Flags)))})");
        }
        return sb.ToString().Replace("\r\n", "\n");
    }

    /// <summary>按空白拆分命令行参数，支持双引号。</summary>
    public static List<string> SplitArgs(string? s)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(s)) return list;
        var cur = new StringBuilder();
        bool q = false, any = false;
        foreach (var c in s)
        {
            if (c == '"') { q = !q; any = true; continue; }
            if (char.IsWhiteSpace(c) && !q)
            {
                if (cur.Length > 0 || any) list.Add(cur.ToString());
                cur.Clear(); any = false;
                continue;
            }
            cur.Append(c);
        }
        if (cur.Length > 0 || any) list.Add(cur.ToString());
        return list;
    }
}
