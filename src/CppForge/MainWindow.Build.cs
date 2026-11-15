using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CppForge.Dialogs;
using CppForge.Models;
using CppForge.Services;

namespace CppForge;

public partial class MainWindow
{
    // ================= 编译器配置 =================

    void RefreshCompilerSets()
    {
        _loadingSets = true;
        _settings.EnsureSets();
        CompilerSetBox.ItemsSource = _settings.CompilerSets.Select(s => s.Name).ToList();
        CompilerSetBox.SelectedIndex = _settings.CurrentSet;
        _loadingSets = false;
    }

    void CompilerSetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSets || CompilerSetBox.SelectedIndex < 0) return;
        _settings.CurrentSet = CompilerSetBox.SelectedIndex;
        _settings.Save();
        var s = _settings.Set;
        SetStatus($"编译器配置：{s.Name}（{s.CppStandard} {(s.DebugInfo ? "-g3 -O0" : s.OptimizeLevel)}{(s.StaticLink && !s.DebugInfo ? " -static" : "")}）",
            CompilerService.IsAvailable(s) ? "Msg.Ok" : "Msg.Warning");
    }

    /// <summary>项目可指定编译器配置名，否则使用工具栏当前配置。</summary>
    CompilerSet ActiveSet => _project != null && _settings.FindSet(_project.CompilerSet) is { } ps ? ps : _settings.Set;

    // ================= 编译与运行 =================

    bool PrepareTarget(out string? singleFile)
    {
        singleFile = null;
        if (_project != null)
        {
            if (_settings.SaveBeforeCompile && !SaveAll()) return false;
            return true;
        }
        var cur = Current;
        if (cur == null)
        {
            SetStatus("没有可编译的文件", "Msg.Warning");
            return false;
        }
        if (cur.FilePath == null || _settings.SaveBeforeCompile && cur.IsModified)
        {
            if (!Save(cur)) return false;
        }
        if (!SourceKinds.IsCompilable(cur.FilePath!))
        {
            MessageBox.Show(this, "当前文件不是 C/C++ 源文件（.c / .cpp），无法单独编译。", "编译", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        singleFile = cur.FilePath;
        return true;
    }

    /// <summary>运行（F10）使用 Release，调试（F5）使用 Debug，两者路径不同，不会互相覆盖。</summary>
    string? TargetExe(bool debug = false)
    {
        if (_project != null) return _project.ExePath(debug);
        var cur = Current;
        return cur?.FilePath != null && SourceKinds.IsCompilable(cur.FilePath) ? BuildFlags.SingleExePath(cur.FilePath, debug) : null;
    }

    void KillRunningProgram()
    {
        try
        {
            if (_runProcess is { HasExited: false })
            {
                _runProcess.Kill(true);
                _runProcess.WaitForExit(1500);
                Output("已结束正在运行的程序");
            }
        }
        catch { }
        _runProcess = null;
    }

    async Task<CompileResult?> CompileAsync(bool debug = false, bool rebuild = false)
    {
        if (_busy || _gdb != null) return null;
        if (!PrepareTarget(out var single)) return null;
        var set = ActiveSet;
        if (!CompilerService.IsAvailable(set))
        {
            MessageBox.Show(this, $"编译器配置「{set.Name}」中没有找到 g++。\n请安装 MinGW-w64，或在 工具 → 编译器配置 中指定其 bin 目录。", "编译", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        KillRunningProgram();
        _busy = true;
        UpdateUi();
        LogBox.Clear();
        ProblemList.ItemsSource = null;
        foreach (var t in _tabs) t.SetProblemLines(Array.Empty<(int, bool)>());
        ShowBottom(LogTab);
        SetStatus(debug ? "正在编译（Debug）…" : rebuild ? "正在全部重新编译…" : "正在编译…", "Msg.Warning");
        Log($"[{DateTime.Now:HH:mm:ss}] 开始{(rebuild ? "全部重新" : "")}编译{(debug ? "（Debug：-g3 -O0）" : "")}");
        CompileResult result;
        try
        {
            result = _project != null
                ? await CompilerService.BuildProjectAsync(_settings, set, _project, debug, rebuild, Log)
                : await CompilerService.CompileSingleAsync(set, single!, debug, Log);
        }
        catch (Exception ex)
        {
            Log("编译出错：" + ex.Message);
            _busy = false;
            UpdateUi();
            return null;
        }
        _busy = false;
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        int errors = result.Problems.Count(p => p.Kind == ProblemKind.Error);
        int warnings = result.Problems.Count(p => p.Kind == ProblemKind.Warning);
        ProblemList.ItemsSource = result.Problems.ToList();
        ProblemCount.Text = (errors + warnings).ToString();
        ProblemBadge.Visibility = errors + warnings > 0 ? Visibility.Visible : Visibility.Collapsed;
        ProblemBadge.SetResourceReference(Border.BackgroundProperty, errors > 0 ? "Msg.Error" : "Msg.Warning");
        foreach (var t in _tabs.Where(t => t.FilePath != null))
        {
            var lines = result.Problems.Where(p => p.Line > 0 && p.Kind != ProblemKind.Note &&
                                                   string.Equals(p.File, t.FilePath, StringComparison.OrdinalIgnoreCase))
                                       .Select(p => (p.Line, p.Kind == ProblemKind.Error));
            t.SetProblemLines(lines);
        }
        Log("");
        if (result.Success)
        {
            long size = File.Exists(result.ExePath) ? new FileInfo(result.ExePath).Length : 0;
            Log($"编译成功：{result.ExePath}");
            var inc = _project != null && _project.BuildSystem == BuildSystem.Builtin ? $" · 重新编译 {result.Compiled} 个，跳过 {result.UpToDate} 个" : "";
            Log($"输出大小 {size / 1024.0:F1} KB · 错误 {errors} · 警告 {warnings}{inc} · 耗时 {result.Elapsed.TotalSeconds:F2} 秒");
            SetStatus($"编译成功（{warnings} 个警告，{result.Elapsed.TotalSeconds:F2} 秒）", warnings > 0 ? "Msg.Warning" : "Msg.Ok");
            if (warnings > 0) ShowBottom(ProblemTab);
        }
        else
        {
            Log($"编译失败：错误 {errors} · 警告 {warnings} · 耗时 {result.Elapsed.TotalSeconds:F2} 秒");
            SetStatus($"编译失败：{errors} 个错误，{warnings} 个警告", "Msg.Error");
            if (result.Problems.Count > 0)
            {
                ShowBottom(ProblemTab);
                var first = result.Problems.FirstOrDefault(p => p.Kind == ProblemKind.Error && p.Line > 0);
                if (first != null) JumpTo(first);
            }
        }
        UpdateUi();
        return result;
    }

    async Task RunAsync()
    {
        if (_busy || _gdb != null) return;
        var exe = TargetExe();
        bool needCompile = exe == null || !File.Exists(exe);
        if (!needCompile)
        {
            // 源文件（含项目中的头文件）比可执行文件新时自动重新编译
            var exeTime = File.GetLastWriteTimeUtc(exe!);
            IEnumerable<string> sources = _project != null ? _project.Files.Select(_project.FullPath) : new[] { Current!.FilePath! };
            needCompile = sources.Any(s => File.Exists(s) && File.GetLastWriteTimeUtc(s) > exeTime) ||
                          _tabs.Any(t => t.IsModified && t.FilePath != null && sources.Contains(t.FilePath, StringComparer.OrdinalIgnoreCase)) ||
                          (_project != null && File.GetLastWriteTimeUtc(_project.FilePath) > exeTime);
        }
        if (needCompile)
        {
            var r = await CompileAsync();
            if (r == null || !r.Success) return;
            exe = r.ExePath;
        }
        await LaunchAsync(exe!);
    }

    async Task CompileAndRunAsync()
    {
        var r = await CompileAsync();
        if (r is { Success: true }) await LaunchAsync(r.ExePath);
    }

    async Task LaunchAsync(string exe)
    {
        KillRunningProgram();
        var args = _project?.RunArguments is { Length: > 0 } pa ? pa : _runArgs;
        var dir = _project?.RunDirectory ?? (Current?.FilePath is { } f ? Path.GetDirectoryName(f) : null);
        var p = await CompilerService.RunInConsoleAsync(ActiveSet, exe, args, dir, Output);
        if (p == null) { ShowBottom(OutputTab); return; }
        _runProcess = p;
        p.EnableRaisingEvents = true;
        var started = DateTime.Now;
        p.Exited += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            Output($"控制台窗口已关闭（运行约 {(DateTime.Now - started).TotalSeconds:F1} 秒）");
            if (_runProcess == p) _runProcess = null;
            UpdateUi();
        });
        SetStatus($"正在运行 {Path.GetFileName(exe)}", "Msg.Note");
        UpdateUi();
    }

    void JumpTo(Problem p)
    {
        if (string.IsNullOrEmpty(p.File) || !File.Exists(p.File)) return;
        var tab = OpenFile(p.File, false);
        tab?.GoTo(Math.Max(1, p.Line), Math.Max(1, p.Column));
    }

    void ProblemList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ProblemList.SelectedItem is Problem p) JumpTo(p);
    }

    void ProblemList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ProblemList.SelectedItem is Problem p) JumpTo(p);
    }

    // ================= 项目选项 / 生成构建文件 =================

    bool RequireProject()
    {
        if (_project != null) return true;
        MessageBox.Show(this, "请先新建或打开一个项目。", "项目", MessageBoxButton.OK, MessageBoxImage.Information);
        return false;
    }

    void OpenProjectOptions(string? selectFile = null)
    {
        if (!RequireProject()) return;
        var dlg = new ProjectOptionsWindow(_project!, _settings, selectFile) { Owner = this };
        TitleBar.Hook(dlg, () => _settings.Theme != "Light");
        if (dlg.ShowDialog() != true) return;
        _project!.Save();
        _runArgs = _project.RunArguments;
        RefreshTree();
        UpdateUi();
        SetStatus("项目选项已保存");
    }

    void ProjectOptions_Click(object sender, RoutedEventArgs e) => OpenProjectOptions();

    void GenMakefile_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        var path = Path.Combine(_project!.Folder, ProjectFileGenerator.MakefileName);
        File.WriteAllText(path, ProjectFileGenerator.Makefile(_project, ActiveSet), new System.Text.UTF8Encoding(false));
        Log($"已生成 {path}");
        Log("可在命令行执行：mingw32-make -f Makefile.win  或  mingw32-make -f Makefile.win MODE=debug");
        ShowBottom(LogTab);
        OpenFile(path, false);
    }

    void GenCMake_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireProject()) return;
        var path = Path.Combine(_project!.Folder, "CMakeLists.txt");
        if (File.Exists(path) && File.ReadLines(path).FirstOrDefault()?.StartsWith("# 由 铸码 C++ 生成") != true &&
            MessageBox.Show(this, "CMakeLists.txt 已存在且不是本 IDE 生成的，要覆盖吗？", "生成 CMakeLists.txt", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        File.WriteAllText(path, ProjectFileGenerator.CMakeLists(_project, ActiveSet), new System.Text.UTF8Encoding(false));
        Log($"已生成 {path}");
        ShowBottom(LogTab);
        OpenFile(path, false);
    }

    // ================= 菜单 =================

    void Compile_Click(object sender, RoutedEventArgs e) => _ = CompileAsync();
    void Run_Click(object sender, RoutedEventArgs e) => _ = RunAsync();
    void CompileRun_Click(object sender, RoutedEventArgs e) => _ = CompileAndRunAsync();
    void Rebuild_Click(object sender, RoutedEventArgs e) => _ = CompileAsync(rebuild: true);
    void StopRun_Click(object sender, RoutedEventArgs e) { KillRunningProgram(); UpdateUi(); }

    void RunArgs_Click(object sender, RoutedEventArgs e)
    {
        var cur = _project?.RunArguments ?? _runArgs;
        var s = InputDialog.Ask(this, "运行参数", "传给程序的命令行参数：", cur);
        if (s == null) return;
        if (_project != null) { _project.RunArguments = s.Trim(); _project.Save(); }
        _runArgs = s.Trim();
    }

    void Clean_Click(object sender, RoutedEventArgs e)
    {
        int n = 0;
        try
        {
            if (_project != null)
            {
                foreach (var d in new[] { Path.Combine(_project.Folder, "obj"), Path.Combine(_project.Folder, "bin"), Path.Combine(_project.Folder, "build") })
                    if (Directory.Exists(d)) { Directory.Delete(d, true); n++; }
            }
            else
            {
                foreach (var exe in new[] { TargetExe(false), TargetExe(true) })
                    if (exe != null && File.Exists(exe)) { File.Delete(exe); n++; }
            }
            SetStatus(n > 0 ? "已清除生成文件" : "没有需要清除的文件");
        }
        catch (Exception ex) { SetStatus("清除失败：" + ex.Message, "Msg.Error"); }
    }
}
