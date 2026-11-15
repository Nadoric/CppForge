using System.IO;
using System.Windows;
using System.Windows.Input;
using CppForge.Dialogs;
using CppForge.Editor;
using CppForge.Models;
using CppForge.Services;

namespace CppForge;

public partial class MainWindow
{
    // ================= 断点 =================

    void ToggleBreakpointAtCaret()
    {
        var cur = Current;
        cur?.ToggleBreakpoint(cur.Editor.TextArea.Caret.Line);
    }

    void OnBreakpointToggled(EditorTab tab, int line, bool added)
    {
        RefreshBreakpointList();
        if (_gdb == null || tab.FilePath == null) return;
        if (added) _gdb.InsertBreakpoint(tab.FilePath, line, tab.BreakpointCondition(line));
        else _gdb.DeleteBreakpoint(tab.FilePath, line);
    }

    /// <summary>编辑断点条件；文件已打开时作用于编辑器，否则直接修改保存的断点。</summary>
    void EditBreakpointCondition(string file, int line)
    {
        var tab = _tabs.FirstOrDefault(t => string.Equals(t.FilePath, file, StringComparison.OrdinalIgnoreCase));
        var old = tab?.BreakpointCondition(line) ?? _marks.Peek(file)?.Breakpoints.FirstOrDefault(b => b.Line == line)?.Condition ?? "";
        var cond = InputDialog.Ask(this, "断点条件", $"{Path.GetFileName(file)} 第 {line} 行\n条件表达式（C/C++ 语法，例如 i == 5 && n > 0；留空表示无条件）：", old);
        if (cond == null) return;
        if (tab != null)
        {
            bool created = tab.SetBreakpointCondition(line, cond);
            if (_gdb != null)
            {
                if (created) _gdb.InsertBreakpoint(file, line, cond);
                else _gdb.SetCondition(file, line, cond);
            }
        }
        else
        {
            var fm = _marks.For(file);
            var bp = fm.Breakpoints.FirstOrDefault(b => b.Line == line);
            if (bp == null) fm.Breakpoints.Add(bp = new BreakpointMark { Line = line });
            bp.Condition = cond.Trim();
            _marks.Save();
            _gdb?.InsertBreakpoint(file, line, cond);
        }
        RefreshBreakpointList();
    }

    void RefreshBreakpointList()
    {
        foreach (var t in _tabs) t.SyncMarks();
        BreakpointList.ItemsSource = _marks.Files.OrderBy(kv => kv.Key)
            .SelectMany(kv => kv.Value.Breakpoints.OrderBy(b => b.Line).Select(b => new BreakpointEntry { File = kv.Key, Line = b.Line, Condition = b.Condition }))
            .ToList();
        BreakpointsTab.Header = BreakpointList.Items.Count > 0 ? $"断点 ({BreakpointList.Items.Count})" : "断点";
    }

    void DeleteBreakpoint(BreakpointEntry b)
    {
        var tab = _tabs.FirstOrDefault(t => string.Equals(t.FilePath, b.File, StringComparison.OrdinalIgnoreCase));
        if (tab != null) { if (tab.BreakpointLines().Contains(b.Line)) tab.ToggleBreakpoint(b.Line); }
        else
        {
            _marks.Peek(b.File)?.Breakpoints.RemoveAll(x => x.Line == b.Line);
            _marks.Save();
            _gdb?.DeleteBreakpoint(b.File, b.Line);
        }
        RefreshBreakpointList();
    }

    /// <summary>参与本次调试的断点：项目模式为项目内文件；单文件模式为该源文件及同目录的头文件。</summary>
    IEnumerable<(string File, BreakpointMark Mark)> DebugBreakpoints(string? single)
    {
        foreach (var t in _tabs) t.SyncMarks();
        foreach (var (file, mark) in _marks.AllBreakpoints())
        {
            bool include = _project != null
                ? _project.Contains(file)
                : single != null && (string.Equals(file, single, StringComparison.OrdinalIgnoreCase) ||
                                     (SourceKinds.IsHeader(file) && string.Equals(Path.GetDirectoryName(file), Path.GetDirectoryName(single), StringComparison.OrdinalIgnoreCase)));
            if (include) yield return (file, mark);
        }
    }

    // ================= 调试会话 =================

    async Task DebugAsync()
    {
        if (_gdb != null)
        {
            if (!_gdb.IsRunning) { ClearDebugLine(); _gdb.Continue(); }
            return;
        }
        var set = ActiveSet;
        var gdbPath = CompilerService.Tool(set, "gdb");
        if (!File.Exists(gdbPath))
        {
            MessageBox.Show(this, $"没有找到 gdb：{gdbPath}\n请确认 MinGW 安装包含 gdb.exe。", "调试", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var single = _project == null ? Current?.FilePath : null;
        var r = await CompileAsync(debug: true);
        if (r is not { Success: true }) return;
        single = _project == null ? Current?.FilePath ?? single : null;

        DebugLogBox.Clear();
        LocalsList.ItemsSource = null;
        StackList.ItemsSource = null;
        var workDir = _project?.RunDirectory ?? (single != null ? Path.GetDirectoryName(single)! : Path.GetDirectoryName(r.ExePath)!);
        try
        {
            _gdb = new GdbSession(gdbPath, r.ExePath, workDir, a => Dispatcher.BeginInvoke(a));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "无法启动 gdb：" + ex.Message, "调试", MessageBoxButton.OK, MessageBoxImage.Error);
            _gdb = null;
            return;
        }
        _gdb.Log += DebugLog;
        _gdb.Running += () => { ClearDebugLine(); SetStatus("调试：程序运行中…（F6 暂停）", "Msg.Note"); UpdateUi(); };
        _gdb.Stopped += OnDebugStopped;
        _gdb.Exited += msg =>
        {
            DebugLog(msg);
            Output("调试结束：" + msg);
            EndDebugSession();
            SetStatus("调试结束：" + msg);
        };
        _gdb.Initialize();
        if (!string.IsNullOrWhiteSpace(_project?.RunArguments ?? _runArgs))
            _gdb.Send("-exec-arguments " + (_project?.RunArguments is { Length: > 0 } pa ? pa : _runArgs));
        int count = 0, conditional = 0;
        foreach (var (file, mark) in DebugBreakpoints(single))
        {
            var f = file; var m = mark;
            _gdb.InsertBreakpoint(f, m.Line, m.Condition, (ok, msg) => { if (!ok) DebugLog($"断点 {Path.GetFileName(f)}:{m.Line} 设置失败：{msg}"); });
            count++;
            if (!string.IsNullOrWhiteSpace(m.Condition)) conditional++;
        }
        DebugLog(count == 0 ? "提示：没有设置断点，程序会一直运行到结束（可按 F6 暂停）。单击行号左侧可设置断点。"
                            : $"已设置 {count} 个断点（其中条件断点 {conditional} 个，包含未打开的文件），开始调试 …");
        DebugLog("程序会在单独的控制台窗口中运行，可在其中输入数据。");
        _gdb.Run();
        ShowBottom(DebugTab);
        UpdateUi();
    }

    void OnDebugStopped(string file, int line, string func, string reason)
    {
        ClearDebugLine();
        SetStatus($"调试暂停：{reason} · {func}()" + (line > 0 ? $" 第 {line} 行" : ""), "Msg.Warning");
        DebugLog($"— {reason}：{func}() {Path.GetFileName(file)}:{line}");
        if (line > 0 && File.Exists(file))
        {
            var tab = OpenFile(file, false);
            if (tab != null)
            {
                tab.SetDebugLine(line);
                tab.GoTo(line);
                _debugTab = tab;
            }
        }
        else
        {
            DebugLog("当前位置没有源码（可能位于库函数中），可使用「单步跳出」返回，或在 CPU 窗口查看反汇编。");
            if (_settings.DebugShowCpuOnSignal && reason.StartsWith("收到信号")) ShowBottom(CpuTab);
        }
        RefreshDebugViews();
        Activate();
        UpdateUi();
    }

    void RefreshDebugViews()
    {
        if (_gdb == null || _gdb.IsRunning) return;
        _gdb.ListFrames(frames => StackList.ItemsSource = frames);
        _gdb.ListLocals(vars => LocalsList.ItemsSource = vars);
        RefreshWatches();
        if (BottomTabs.SelectedItem == CpuTab) RefreshCpu();
        if (BottomTabs.SelectedItem == MemoryTab && MemAddrBox.Text.Trim().Length > 0) ReadMemory();
    }

    void StackList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_gdb == null || _gdb.IsRunning || StackList.SelectedItem is not StackFrameInfo f) return;
        _gdb.SelectFrame(f.Level, () =>
        {
            _gdb?.ListLocals(vars => LocalsList.ItemsSource = vars);
            RefreshWatches();
        });
        if (f.Line > 0 && File.Exists(f.File)) OpenFile(f.File, false)?.GoTo(f.Line);
    }

    void EvalBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var expr = EvalBox.Text.Trim();
        if (expr.Length == 0) return;
        if (_gdb == null || _gdb.IsRunning) { DebugLog("请在程序暂停时求值。"); return; }
        if (expr.StartsWith('-'))
        {
            _gdb.Send(expr, (cls, r) => DebugLog($"^{cls} {string.Join(", ", r.Select(kv => kv.Key + "=" + (kv.Value as string ?? "{…}")))}"));
        }
        else _gdb.Evaluate(expr, v => DebugLog($"{expr} = {v}"));
        EvalBox.SelectAll();
    }

    void OnHoverEval(EditorTab tab, string expr, Action<string> show)
    {
        if (_gdb == null || _gdb.IsRunning) return;
        _gdb.Evaluate(expr, v => { if (!v.StartsWith("<No symbol")) show(GdbSession.Compact(v)); }, quiet: true);
    }

    void ClearDebugLine()
    {
        foreach (var t in _tabs) if (t.DebugLine != 0) t.SetDebugLine(0);
    }

    void EndDebugSession()
    {
        var g = _gdb;
        _gdb = null;
        ClearDebugLine();
        if (g != null)
        {
            try { g.Dispose(); } catch { }
        }
        foreach (var w in _watches) w.Value = "（未调试）";
        UpdateUi();
    }

    void StopDebug()
    {
        if (_gdb == null) return;
        DebugLog("已停止调试");
        EndDebugSession();
        SetStatus("已停止调试");
    }

    void PauseDebug()
    {
        if (_gdb == null || !_gdb.IsRunning) return;
        if (_gdb.Pause()) DebugLog("正在暂停程序 …");
        else DebugLog("暂停失败：无法中断被调试进程（可能尚未启动或已结束）。");
    }

    void RunToCursor()
    {
        var cur = Current;
        if (_gdb == null || _gdb.IsRunning || cur?.FilePath == null) return;
        ClearDebugLine();
        _gdb.RunToCursor(cur.FilePath, cur.Editor.TextArea.Caret.Line);
    }

    // ================= 监视 =================

    void AddWatch(string expr)
    {
        expr = expr.Trim();
        if (expr.Length == 0 || _watches.Any(w => w.Name == expr)) return;
        var w = new WatchEntry { Name = expr, Value = _gdb == null ? "（未调试）" : "…" };
        _watches.Add(w);
        _settings.Watches = _watches.Select(x => x.Name).ToList();
        if (_gdb != null && !_gdb.IsRunning) _gdb.Evaluate(expr, v => w.Value = GdbSession.Compact(v), quiet: true);
    }

    void RefreshWatches()
    {
        if (_gdb == null || _gdb.IsRunning) return;
        foreach (var w in _watches)
        {
            var entry = w;
            _gdb.Evaluate(entry.Name, v => entry.Value = GdbSession.Compact(v), quiet: true);
        }
    }

    void WatchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        AddWatch(WatchBox.Text);
        WatchBox.Clear();
    }

    void RemoveSelectedWatch()
    {
        if (WatchList.SelectedItem is WatchEntry w) _watches.Remove(w);
        _settings.Watches = _watches.Select(x => x.Name).ToList();
    }

    void WatchList_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Delete) RemoveSelectedWatch(); }
    void RemoveWatch_Click(object sender, RoutedEventArgs e) => RemoveSelectedWatch();

    void AddWatch_Click(object sender, RoutedEventArgs e)
    {
        var sel = Current?.Editor.SelectedText ?? "";
        if (sel.Length == 0 && Current is { } t) sel = t.ExpressionAt(t.Editor.CaretOffset);
        var expr = InputDialog.Ask(this, "添加监视", "表达式：", sel);
        if (expr == null) return;
        AddWatch(expr);
        ShowBottom(DebugTab);
        VarTabs.SelectedItem = WatchTab;
    }

    // ================= CPU / 内存 =================

    void RefreshCpu()
    {
        if (_gdb == null || _gdb.IsRunning) { AsmList.ItemsSource = null; RegisterList.ItemsSource = null; return; }
        _gdb.ListRegisters(regs => RegisterList.ItemsSource = regs);
        _gdb.Disassemble(lines =>
        {
            AsmList.ItemsSource = lines;
            var cur = lines.FirstOrDefault(l => l.IsCurrent);
            if (cur != null) AsmList.ScrollIntoView(cur);
        });
    }

    void ReadMemory()
    {
        var addr = MemAddrBox.Text.Trim();
        if (addr.Length == 0) return;
        if (_gdb == null || _gdb.IsRunning) { MemoryBox.Text = "请在调试暂停时读取内存。"; return; }
        int size = MemSizeBox.SelectedItem is int n ? n : 128;
        _gdb.ReadMemory(addr, size, text => MemoryBox.Text = $"{addr}（{size} 字节）\n\n{text}");
    }

    void ShowCpu_Click(object sender, RoutedEventArgs e) { ShowBottom(CpuTab); RefreshCpu(); }
    void ShowMemory_Click(object sender, RoutedEventArgs e) { ShowBottom(MemoryTab); MemAddrBox.Focus(); }
    void RefreshCpu_Click(object sender, RoutedEventArgs e) => RefreshCpu();
    void ReadMemory_Click(object sender, RoutedEventArgs e) => ReadMemory();
    void MemAddrBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) ReadMemory(); }

    void StepInstruction_Click(object sender, RoutedEventArgs e)
    {
        if (_gdb == null || _gdb.IsRunning) return;
        ClearDebugLine();
        _gdb.StepInstruction();
        if (BottomTabs.SelectedItem != CpuTab) ShowBottom(CpuTab);
    }

    // ================= 断点列表 =================

    void BreakpointList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (BreakpointList.SelectedItem is BreakpointEntry b && File.Exists(b.File)) OpenFile(b.File, false)?.GoTo(b.Line);
    }

    void BreakpointList_KeyDown(object sender, KeyEventArgs e)
    {
        if (BreakpointList.SelectedItem is not BreakpointEntry b) return;
        if (e.Key == Key.Delete) DeleteBreakpoint(b);
        else if (e.Key == Key.Enter && File.Exists(b.File)) OpenFile(b.File, false)?.GoTo(b.Line);
    }

    void BreakpointListCondition_Click(object sender, RoutedEventArgs e)
    {
        if (BreakpointList.SelectedItem is BreakpointEntry b) EditBreakpointCondition(b.File, b.Line);
    }

    void BreakpointListDelete_Click(object sender, RoutedEventArgs e)
    {
        if (BreakpointList.SelectedItem is BreakpointEntry b) DeleteBreakpoint(b);
    }

    // ================= 菜单 =================

    void Debug_Click(object sender, RoutedEventArgs e) => _ = DebugAsync();
    void DebugStop_Click(object sender, RoutedEventArgs e) => StopDebug();
    void Pause_Click(object sender, RoutedEventArgs e) => PauseDebug();
    void StepOver_Click(object sender, RoutedEventArgs e) => _gdb?.StepOver();
    void StepInto_Click(object sender, RoutedEventArgs e) => _gdb?.StepInto();
    void StepOut_Click(object sender, RoutedEventArgs e) => _gdb?.StepOut();
    void RunToCursor_Click(object sender, RoutedEventArgs e) => RunToCursor();
    void ToggleBp_Click(object sender, RoutedEventArgs e) => ToggleBreakpointAtCaret();
    void BpCondition_Click(object sender, RoutedEventArgs e)
    {
        if (Current?.FilePath is { } f) EditBreakpointCondition(f, Current.Editor.TextArea.Caret.Line);
    }
    void ClearBp_Click(object sender, RoutedEventArgs e)
    {
        foreach (var t in _tabs) t.ClearBreakpoints();
        foreach (var fm in _marks.Files.Values) fm.Breakpoints.Clear();
        _marks.Save();
        RefreshBreakpointList();
    }
}
