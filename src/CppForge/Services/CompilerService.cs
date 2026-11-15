using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using CppForge.Models;

namespace CppForge.Services;

public sealed class CompileResult
{
    public bool Success { get; set; }
    public string ExePath { get; set; } = "";
    public List<Problem> Problems { get; } = new();
    public TimeSpan Elapsed { get; set; }
    /// <summary>增量编译时实际重新编译的源文件数。</summary>
    public int Compiled { get; set; }
    public int UpToDate { get; set; }
    public bool Linked { get; set; }
}

/// <summary>调用 MinGW g++/gcc（或 mingw32-make / CMake）编译，解析 gcc 报错。</summary>
public static class CompilerService
{
    /// <summary>自动探测编译器目录（含 g++.exe 的 bin 目录）。</summary>
    public static string Detect()
    {
        var candidates = new List<string>
        {
            @"D:\mingw64\bin",
            Path.Combine(AppContext.BaseDirectory, "mingw64", "bin"),
            Path.Combine(AppContext.BaseDirectory, "MinGW64", "bin"),
            @"C:\mingw64\bin",
            @"C:\msys64\ucrt64\bin",
            @"C:\msys64\mingw64\bin",
            @"C:\MinGW\bin",
            @"C:\Program Files\RedPanda-Cpp\mingw64\bin",
            @"C:\Program Files (x86)\Dev-Cpp\MinGW64\bin",
        };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (!string.IsNullOrWhiteSpace(dir)) candidates.Add(dir.Trim().Trim('"'));
        foreach (var c in candidates)
        {
            try { if (File.Exists(Path.Combine(c, "g++.exe"))) return c; } catch { }
        }
        return "";
    }

    public static string BinDir(CompilerSet s) => string.IsNullOrWhiteSpace(s.BinDir) ? Detect() : s.BinDir.Trim();

    public static string Tool(CompilerSet s, string name)
    {
        var dir = BinDir(s);
        return string.IsNullOrEmpty(dir) ? name + ".exe" : Path.Combine(dir, name + ".exe");
    }

    public static bool IsAvailable(CompilerSet s) => File.Exists(Tool(s, "g++"));

    /// <summary>查找 cmake.exe：设置 → PATH → 常见安装位置。</summary>
    public static string? FindCMake(AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.CMakePath) && File.Exists(settings.CMakePath)) return settings.CMakePath;
        return FindOnPath("cmake.exe", @"C:\Program Files\CMake\bin", @"D:\Program Files\CMake\bin", @"C:\Program Files (x86)\CMake\bin");
    }

    /// <summary>查找外部格式化工具：astyle 优先，其次 clang-format。</summary>
    public static (string? path, bool isAStyle) FindFormatter(AppSettings settings, CompilerSet set)
    {
        if (!string.IsNullOrWhiteSpace(settings.AStylePath) && File.Exists(settings.AStylePath))
            return (settings.AStylePath, !Path.GetFileName(settings.AStylePath).StartsWith("clang", StringComparison.OrdinalIgnoreCase));
        var bin = BinDir(set);
        var a = FindOnPath("astyle.exe", bin, @"C:\Program Files\RedPanda-Cpp", @"C:\Program Files\AStyle\bin");
        if (a != null) return (a, true);
        var c = FindOnPath("clang-format.exe", bin, @"C:\Program Files\LLVM\bin");
        return (c, false);
    }

    static string? FindOnPath(string exe, params string[] extra)
    {
        foreach (var d in extra.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)))
        {
            if (string.IsNullOrWhiteSpace(d)) continue;
            try
            {
                var p = Path.Combine(d.Trim().Trim('"'), exe);
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        return null;
    }

    static string Q(string p) => "\"" + p + "\"";

    // ---------- 单文件 ----------

    public static async Task<CompileResult> CompileSingleAsync(CompilerSet s, string source, bool debug, Action<string> log, CancellationToken ct = default)
    {
        var exe = BuildFlags.SingleExePath(source, debug);
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        bool isC = SourceKinds.IsC(source);
        var tool = Tool(s, isC ? "gcc" : "g++");
        var args = $"{Q(source)} -o {Q(exe)} {BuildFlags.Compile(s, debug, isC)} {BuildFlags.Link(s, debug)}".TrimEnd();
        var result = new CompileResult { ExePath = exe };
        var sw = Stopwatch.StartNew();
        log($"编译器配置: {s.Name}  ({tool})");
        log($"命令: {Path.GetFileName(tool)} {args}");
        log("");
        TryDelete(exe, log);
        int code = await RunToolAsync(tool, args, Path.GetDirectoryName(source)!, result, log, ct);
        sw.Stop();
        result.Elapsed = sw.Elapsed;
        result.Success = code == 0 && File.Exists(exe);
        result.Compiled = 1;
        result.Linked = result.Success;
        return result;
    }

    // ---------- 项目 ----------

    public static Task<CompileResult> BuildProjectAsync(AppSettings settings, CompilerSet set, CppProject p, bool debug, bool rebuild, Action<string> log, CancellationToken ct = default)
    {
        var s = p.Effective(set);
        return p.BuildSystem switch
        {
            BuildSystem.Makefile => BuildWithMakeAsync(s, set, p, debug, rebuild, log, ct),
            BuildSystem.CMake => BuildWithCMakeAsync(settings, s, set, p, debug, rebuild, log, ct),
            _ => BuildIncrementalAsync(s, p, debug, rebuild, log, ct),
        };
    }

    /// <summary>内置增量编译：gcc -MMD 生成依赖文件，只重新编译过期的源文件；编译选项变化也会触发重编。</summary>
    static async Task<CompileResult> BuildIncrementalAsync(CompilerSet s, CppProject p, bool debug, bool rebuild, Action<string> log, CancellationToken ct)
    {
        var exePath = p.ExePath(debug);
        var result = new CompileResult { ExePath = exePath };
        var sw = Stopwatch.StartNew();
        var sources = p.SourceFiles.Where(File.Exists).ToList();
        if (sources.Count == 0)
        {
            log("项目中没有可编译的源文件（.c / .cpp）。");
            result.Problems.Add(new Problem { Kind = ProblemKind.Error, Message = "项目中没有可编译的源文件" });
            return result;
        }
        bool allC = sources.All(SourceKinds.IsC);
        var objDir = Path.Combine(p.Folder, "obj", debug ? "debug" : "release");
        if (rebuild && Directory.Exists(objDir))
        {
            log("全部重新编译：清除 " + objDir);
            try { Directory.Delete(objDir, true); } catch (Exception ex) { log("警告: 无法清除 obj 目录：" + ex.Message); }
        }
        Directory.CreateDirectory(objDir);
        Directory.CreateDirectory(Path.GetDirectoryName(exePath)!);
        log($"项目: {p.Name}（{sources.Count} 个源文件，{(debug ? "Debug" : "Release")}，编译器配置：{s.Name}）");
        var objs = new List<string>();
        bool ok = true;
        foreach (var src in sources)
        {
            ct.ThrowIfCancellationRequested();
            bool isC = SourceKinds.IsC(src);
            var tool = Tool(s, isC ? "gcc" : "g++");
            var obj = Path.Combine(objDir, DepFile.ObjName(p.Relative(src)));
            var dep = Path.ChangeExtension(obj, ".d");
            var sigFile = obj + ".flags";
            objs.Add(obj);
            var flags = BuildFlags.Compile(s, debug, isC, (p.CompileFlags + " " + p.OptionsFor(src).Flags).Trim());
            var signature = tool + "\n" + flags;
            if (DepFile.NeedsRebuild(obj, src, dep, sigFile, signature, p.Folder, out var reason))
            {
                var args = $"-c {Q(src)} -o {Q(obj)} {flags} -MMD -MP -MF {Q(dep)}";
                log($"> [{reason}] {Path.GetFileName(tool)} {args}");
                int code = await RunToolAsync(tool, args, p.Folder, result, log, ct);
                result.Compiled++;
                if (code != 0)
                {
                    ok = false;
                    TryDelete(obj, _ => { });
                }
                else File.WriteAllText(sigFile, signature);
            }
            else
            {
                result.UpToDate++;
            }
        }
        if (result.UpToDate > 0) log($"{result.UpToDate} 个源文件已是最新，跳过编译。");
        if (ok)
        {
            var linker = Tool(s, allC ? "gcc" : "g++");
            var args = string.Join(" ", objs.Select(Q)) + $" -o {Q(exePath)} {BuildFlags.Link(s, debug, p.LinkFlags)}".TrimEnd();
            var linkSigFile = Path.Combine(objDir, "link.flags");
            var linkSig = linker + "\n" + args;
            bool needLink = result.Compiled > 0 || !File.Exists(exePath) || !File.Exists(linkSigFile) || File.ReadAllText(linkSigFile) != linkSig ||
                            objs.Any(o => File.GetLastWriteTimeUtc(o) > File.GetLastWriteTimeUtc(exePath));
            if (needLink)
            {
                TryDelete(exePath, log);
                log($"> {Path.GetFileName(linker)} {args}");
                int code = await RunToolAsync(linker, args, p.Folder, result, log, ct);
                ok = code == 0 && File.Exists(exePath);
                if (ok) File.WriteAllText(linkSigFile, linkSig);
                result.Linked = ok;
            }
            else log("可执行文件已是最新，无需链接。");
        }
        sw.Stop();
        result.Elapsed = sw.Elapsed;
        result.Success = ok && File.Exists(exePath);
        return result;
    }

    /// <summary>生成 Makefile.win 并用 mingw32-make 编译。</summary>
    static async Task<CompileResult> BuildWithMakeAsync(CompilerSet s, CompilerSet baseSet, CppProject p, bool debug, bool rebuild, Action<string> log, CancellationToken ct)
    {
        var exePath = p.ExePath(debug);
        var result = new CompileResult { ExePath = exePath };
        var sw = Stopwatch.StartNew();
        var mkPath = Path.Combine(p.Folder, ProjectFileGenerator.MakefileName);
        var content = ProjectFileGenerator.Makefile(p, baseSet);
        if (!File.Exists(mkPath) || File.ReadAllText(mkPath) != content)
        {
            File.WriteAllText(mkPath, content, new UTF8Encoding(false));
            log("已生成 " + mkPath);
        }
        var mode = debug ? "debug" : "release";
        Directory.CreateDirectory(Path.Combine(p.Folder, "obj", mode));
        Directory.CreateDirectory(Path.Combine(p.Folder, "bin", mode));
        var make = Tool(s, "mingw32-make");
        if (!File.Exists(make)) make = Tool(s, "make");
        var args = $"-f {ProjectFileGenerator.MakefileName} MODE={mode} -j{Math.Clamp(Environment.ProcessorCount, 1, 16)}" + (rebuild ? " -B" : "");
        log($"> {Path.GetFileName(make)} {args}");
        int code = await RunToolAsync(make, args, p.Folder, result, log, ct);
        sw.Stop();
        result.Elapsed = sw.Elapsed;
        result.Success = code == 0 && File.Exists(exePath);
        return result;
    }

    /// <summary>用 CMake（MinGW Makefiles 生成器）配置并编译，构建目录为 build/debug 或 build/release。</summary>
    static async Task<CompileResult> BuildWithCMakeAsync(AppSettings settings, CompilerSet s, CompilerSet baseSet, CppProject p, bool debug, bool rebuild, Action<string> log, CancellationToken ct)
    {
        var exePath = p.ExePath(debug);
        var result = new CompileResult { ExePath = exePath };
        var sw = Stopwatch.StartNew();
        var cmake = FindCMake(settings);
        if (cmake == null)
        {
            log("没有找到 cmake.exe，请在 工具 → 选项 → 工具 中指定。");
            result.Problems.Add(new Problem { Kind = ProblemKind.Error, Message = "找不到 CMake" });
            return result;
        }
        var lists = Path.Combine(p.Folder, "CMakeLists.txt");
        const string Marker = "# 由 铸码 C++ 生成";
        bool ours = !File.Exists(lists) || File.ReadLines(lists).FirstOrDefault()?.StartsWith(Marker) == true;
        if (ours)
        {
            var content = ProjectFileGenerator.CMakeLists(p, baseSet);
            if (!File.Exists(lists) || File.ReadAllText(lists) != content)
            {
                File.WriteAllText(lists, content, new UTF8Encoding(false));
                log("已生成 " + lists);
            }
        }
        else log("使用项目中已有的 CMakeLists.txt（非本 IDE 生成，不会覆盖）。");
        var mode = debug ? "debug" : "release";
        var buildDir = Path.Combine(p.Folder, "build", mode);
        if (!File.Exists(Path.Combine(buildDir, "CMakeCache.txt")))
        {
            var bin = BinDir(s);
            var cfg = $"-S {Q(p.Folder)} -B {Q(buildDir)} -G \"MinGW Makefiles\" -DCMAKE_BUILD_TYPE={(debug ? "Debug" : "Release")}";
            if (bin != "")
                cfg += (p.SourceFiles.Any(SourceKinds.IsC) ? $" -DCMAKE_C_COMPILER={Q(Path.Combine(bin, "gcc.exe").Replace('\\', '/'))}" : "") + $" -DCMAKE_CXX_COMPILER={Q(Path.Combine(bin, "g++.exe").Replace('\\', '/'))} -DCMAKE_MAKE_PROGRAM={Q(Path.Combine(bin, "mingw32-make.exe").Replace('\\', '/'))}";
            log($"> cmake {cfg}");
            int c1 = await RunToolAsync(cmake, cfg, p.Folder, result, log, ct, Tool(s, "g++"));
            if (c1 != 0)
            {
                sw.Stop();
                result.Elapsed = sw.Elapsed;
                return result;
            }
        }
        var bargs = $"--build {Q(buildDir)} -j {Math.Clamp(Environment.ProcessorCount, 1, 16)}" + (rebuild ? " --clean-first" : "");
        log($"> cmake {bargs}");
        int code = await RunToolAsync(cmake, bargs, buildDir, result, log, ct, Tool(s, "g++"));
        if (code == 0 && !File.Exists(exePath))
        {
            // 用户自己的 CMakeLists：取构建目录中最新的 exe
            var newest = Directory.EnumerateFiles(buildDir, "*.exe", SearchOption.AllDirectories)
                .Where(f => !f.Contains("CMakeFiles")).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if (newest != null) result.ExePath = newest;
        }
        sw.Stop();
        result.Elapsed = sw.Elapsed;
        result.Success = code == 0 && File.Exists(result.ExePath);
        return result;
    }

    static void TryDelete(string exe, Action<string> log)
    {
        try { if (File.Exists(exe)) File.Delete(exe); }
        catch { log($"警告: 无法覆盖 {Path.GetFileName(exe)}，程序可能仍在运行，请先关闭它。"); }
    }

    /// <param name="pathTool">其所在目录会加到 PATH 前面（默认是 tool 自身）。</param>
    static async Task<int> RunToolAsync(string tool, string args, string workDir, CompileResult result, Action<string> log, CancellationToken ct, string? pathTool = null)
    {
        var psi = new ProcessStartInfo(tool, args)
        {
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        var binDir = Path.GetDirectoryName(pathTool ?? tool);
        if (!string.IsNullOrEmpty(binDir))
            psi.Environment["PATH"] = binDir + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        psi.Environment["LC_ALL"] = "C";
        psi.Environment["LANG"] = "C";
        using var proc = new Process { StartInfo = psi };
        var gate = new object();
        void OnLine(string? line)
        {
            if (line == null) return;
            lock (gate)
            {
                log(line);
                var pr = GccParser.Parse(line, workDir);
                if (pr != null) result.Problems.Add(pr);
            }
        }
        try
        {
            proc.Start();
        }
        catch (Exception ex)
        {
            log($"无法启动 {tool}：{ex.Message}");
            log("请在 工具 → 选项 → 编译器配置 中指定 MinGW 的 bin 目录。");
            result.Problems.Add(new Problem { Kind = ProblemKind.Error, Message = $"找不到工具：{tool}" });
            return -1;
        }
        var outTask = SmartLineReader.PumpAsync(proc.StandardOutput.BaseStream, OnLine);
        var errTask = SmartLineReader.PumpAsync(proc.StandardError.BaseStream, OnLine);
        using (ct.Register(() => { try { proc.Kill(true); } catch { } }))
            await proc.WaitForExitAsync(CancellationToken.None);
        await Task.WhenAll(outTask, errTask);
        return proc.ExitCode;
    }

    // ---------- 外部格式化 ----------

    /// <summary>通过标准输入输出调用 astyle / clang-format。失败返回 null。</summary>
    public static async Task<string?> RunFormatterAsync(string tool, bool isAStyle, string style, int tabSize, bool spaces, string text)
    {
        var args = isAStyle
            ? $"--style={style} {(spaces ? $"--indent=spaces={tabSize}" : $"--indent=tab={tabSize}")} --pad-oper --pad-header --unpad-paren --indent-switches --align-pointer=name --keep-one-line-blocks --suffix=none"
            : $"--assume-filename=code.cpp --style=\"{{BasedOnStyle: LLVM, IndentWidth: {tabSize}, UseTab: {(spaces ? "Never" : "Always")}}}\"";
        var psi = new ProcessStartInfo(tool, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
        };
        try
        {
            using var p = Process.Start(psi)!;
            var read = p.StandardOutput.ReadToEndAsync();
            await p.StandardInput.WriteAsync(text);
            p.StandardInput.Close();
            var output = await read;
            if (!p.WaitForExit(10000)) { try { p.Kill(); } catch { } return null; }
            return p.ExitCode == 0 && output.Length > 0 ? output : null;
        }
        catch { return null; }
    }

    // ---------- 运行 ----------

    static string? _pauser;

    /// <summary>首次使用时用 g++ 编译内置的 consolepauser.cpp。</summary>
    public static async Task<string?> EnsureConsolePauserAsync(CompilerSet s, Action<string> log)
    {
        if (_pauser != null && File.Exists(_pauser)) return _pauser;
        var dir = Path.Combine(AppSettings.Folder, "tools");
        var exe = Path.Combine(dir, "consolepauser.exe");
        var src = Path.Combine(dir, "consolepauser.cpp");
        var text = ReadResource("consolepauser.cpp");
        bool upToDate = File.Exists(exe) && File.Exists(src) && File.ReadAllText(src) == text;
        if (upToDate) return _pauser = exe;
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(src, text, new UTF8Encoding(false));
            var r = new CompileResult();
            log("首次运行：正在编译 consolepauser ...");
            int code = await RunToolAsync(Tool(s, "g++"), $"{Q(src)} -o {Q(exe)} -O2 -static", dir, r, _ => { }, default);
            if (code == 0 && File.Exists(exe)) return _pauser = exe;
            log("提示: 无法编译 consolepauser，改用 cmd 暂停方式运行。");
        }
        catch (Exception ex) { log("提示: consolepauser 准备失败：" + ex.Message); }
        return null;
    }

    public static string ReadResource(string name)
    {
        var asm = Assembly.GetExecutingAssembly();
        var res = asm.GetManifestResourceNames().First(n => n.EndsWith(name, StringComparison.OrdinalIgnoreCase));
        using var st = asm.GetManifestResourceStream(res)!;
        using var rd = new StreamReader(st, Encoding.UTF8);
        return rd.ReadToEnd();
    }

    /// <summary>在外部控制台中运行程序，结束后暂停（类似 Dev-C++ / 小熊猫的 consolepauser）。</summary>
    public static async Task<Process?> RunInConsoleAsync(CompilerSet s, string exe, string arguments, string? workDir, Action<string> log)
    {
        if (!File.Exists(exe))
        {
            log($"找不到可执行文件：{exe}，请先编译。");
            return null;
        }
        var pauser = await EnsureConsolePauserAsync(s, log);
        ProcessStartInfo psi;
        if (pauser != null)
        {
            psi = new ProcessStartInfo(pauser, $"{Q(exe)} {arguments}".TrimEnd());
        }
        else
        {
            var cmdLine = $"/v:on /c \"title {Path.GetFileName(exe)} & {Q(exe)} {arguments} & echo. & echo -------------------------------- & echo 进程已结束，返回值 !errorlevel! & pause\"";
            psi = new ProcessStartInfo("cmd.exe", cmdLine);
        }
        psi.UseShellExecute = false;
        psi.CreateNoWindow = false;
        psi.WorkingDirectory = !string.IsNullOrEmpty(workDir) && Directory.Exists(workDir) ? workDir : Path.GetDirectoryName(exe)!;
        var binDir = BinDir(s);
        if (!string.IsNullOrEmpty(binDir))
            psi.Environment["PATH"] = binDir + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        try
        {
            var p = Process.Start(psi);
            log($"已在外部控制台运行：{exe} {arguments}");
            return p;
        }
        catch (Exception ex)
        {
            log("运行失败：" + ex.Message);
            return null;
        }
    }
}
