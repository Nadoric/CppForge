using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace CppForge.Services;

public sealed class StackFrameInfo
{
    public int Level { get; init; }
    public string Function { get; init; } = "";
    public string File { get; init; } = "";
    public int Line { get; init; }
    public string Address { get; init; } = "";
    public string Display => $"#{Level}  {Function}" + (Line > 0 ? $"  —  {Path.GetFileName(File)}:{Line}" : string.IsNullOrEmpty(Address) ? "" : $"  —  {Address}");
}

public sealed class VariableInfo
{
    public string Name { get; init; } = "";
    public string Type { get; init; } = "";
    public string Value { get; set; } = "";
}

public sealed class RegisterInfo
{
    public string Name { get; init; } = "";
    public string Value { get; init; } = "";
    public bool Changed { get; init; }
}

public sealed class AsmLine
{
    public string Address { get; init; } = "";
    public string Location { get; init; } = "";
    public string Instruction { get; init; } = "";
    public bool IsCurrent { get; init; }
    public string Display => $"{(IsCurrent ? "→" : " ")} {Address}  {Location,-24}  {Instruction}";
}

/// <summary>通过 GDB/MI 驱动 gdb 的调试会话。</summary>
public sealed class GdbSession : IDisposable
{
    readonly Process _proc;
    readonly Dictionary<int, Action<string, MiTuple>> _pending = new();
    readonly Dictionary<string, int> _bpNumbers = new(StringComparer.OrdinalIgnoreCase);
    int _token = 1;
    readonly Action<Action> _ui;
    List<string>? _regNames;
    Dictionary<string, string> _lastRegs = new();

    public event Action<string>? Log;              // gdb 控制台/日志输出
    public event Action<string, int, string, string>? Stopped; // file, line, func, reason
    public event Action<string>? Exited;           // 退出说明
    public event Action? Running;
    public bool IsRunning { get; private set; }
    public bool HasExited { get; private set; }
    public int InferiorPid { get; private set; }

    public GdbSession(string gdbPath, string exePath, string workDir, Action<Action> uiInvoke)
    {
        _ui = uiInvoke;
        var psi = new ProcessStartInfo(gdbPath, $"--interpreter=mi2 -q -nx \"{exePath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Directory.Exists(workDir) ? workDir : Path.GetDirectoryName(exePath)!,
        };
        var bin = Path.GetDirectoryName(gdbPath);
        if (!string.IsNullOrEmpty(bin))
            psi.Environment["PATH"] = bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        psi.Environment["LC_ALL"] = "C";
        psi.StandardInputEncoding = SmartLineReader.Ansi;
        _proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _proc.Exited += (_, _) => _ui(() => { if (!HasExited && !_disposed) { HasExited = true; Exited?.Invoke("调试器已退出"); } });
        _proc.Start();
        _proc.StandardInput.AutoFlush = true;
        _ = SmartLineReader.PumpAsync(_proc.StandardOutput.BaseStream, l => _ui(() => { if (!_disposed) Handle(l); }));
        _ = SmartLineReader.PumpAsync(_proc.StandardError.BaseStream, l => _ui(() => { if (!_disposed) Log?.Invoke(l); }));
    }

    bool _disposed;
    int _autoFinish;
    bool _pausing;

    void Handle(string line)
    {
        if (line.StartsWith("(gdb)")) return;
        int i = 0;
        while (i < line.Length && char.IsDigit(line[i])) i++;
        int token = i > 0 ? int.Parse(line[..i]) : 0;
        if (i >= line.Length) return;
        char kind = line[i];
        string rest = line[(i + 1)..];
        switch (kind)
        {
            case '~':
            case '@':
            case '&':
            {
                int p = 0;
                var text = rest.StartsWith('"') ? MiParser.ParseCString(rest, ref p) : rest;
                Log?.Invoke(text.TrimEnd('\n'));
                break;
            }
            case '^':
            {
                int comma = rest.IndexOf(',');
                var cls = comma < 0 ? rest : rest[..comma];
                var results = comma < 0 ? new MiTuple() : MiParser.ParseResults(rest, comma + 1);
                if (cls == "error" && !(token > 0 && _quiet.Remove(token))) Log?.Invoke("gdb: " + results.Str("msg"));
                if (cls == "running") { IsRunning = true; Running?.Invoke(); }
                if (token > 0 && _pending.Remove(token, out var cb)) cb(cls, results);
                break;
            }
            case '*':
            {
                int comma = rest.IndexOf(',');
                var cls = comma < 0 ? rest : rest[..comma];
                var results = comma < 0 ? new MiTuple() : MiParser.ParseResults(rest, comma + 1);
                if (cls == "running") { IsRunning = true; Running?.Invoke(); }
                else if (cls == "stopped") OnStopped(results);
                break;
            }
            case '=':
            {
                int comma = rest.IndexOf(',');
                var cls = comma < 0 ? rest : rest[..comma];
                if (cls == "thread-group-started" && comma > 0)
                {
                    var r = MiParser.ParseResults(rest, comma + 1);
                    if (int.TryParse(r.Str("pid"), out var pid)) InferiorPid = pid;
                }
                break;
            }
        }
    }

    readonly HashSet<int> _quiet = new();

    void OnStopped(MiTuple r)
    {
        IsRunning = false;
        var reason = r.Str("reason");
        if (reason.StartsWith("exited"))
        {
            var msg = reason switch
            {
                "exited-normally" => "程序正常退出，返回值 0",
                "exited" => $"程序退出，返回值 {OctalToInt(r.Str("exit-code"))}",
                _ => $"程序因信号 {r.Str("signal-name")} 终止",
            };
            HasExited = true;
            Exited?.Invoke(msg);
            return;
        }
        var frame = r.Tuple("frame");
        if (_pausing)
        {
            // DebugBreakProcess 会在新线程里触发 SIGTRAP，切回主线程显示用户代码位置
            _pausing = false;
            Send("-thread-select 1", (cls, res) =>
            {
                var f = res.Tuple("frame");
                RaiseStopped(f, "已暂停");
            });
            return;
        }
        // 单步落入没有源码的库函数时，自动跳出回到用户代码
        if (reason == "end-stepping-range" && string.IsNullOrEmpty(frame?.Str("fullname")) && _autoFinish < 6)
        {
            _autoFinish++;
            Send("-exec-finish");
            return;
        }
        _autoFinish = 0;
        var why = reason switch
        {
            "breakpoint-hit" => "命中断点",
            "end-stepping-range" => "单步完成",
            "function-finished" => "已跳出函数",
            "location-reached" => "已运行到光标处",
            "signal-received" => $"收到信号 {r.Str("signal-name")}（{r.Str("signal-meaning")}）",
            _ => string.IsNullOrEmpty(reason) ? "已暂停" : reason,
        };
        RaiseStopped(frame, why);
    }

    void RaiseStopped(MiTuple? frame, string why)
    {
        string file = frame?.Str("fullname") ?? "";
        if (string.IsNullOrEmpty(file)) file = frame?.Str("file") ?? "";
        int.TryParse(frame?.Str("line"), out var line);
        var func = frame?.Str("func") ?? "";
        if (func == "") func = frame?.Str("addr") ?? "";
        Stopped?.Invoke(NormalizePath(file), line, func, why);
    }

    static long OctalToInt(string s)
    {
        try { return Convert.ToInt64(s, 8); } catch { return 0; }
    }

    public static string NormalizePath(string f)
    {
        if (string.IsNullOrEmpty(f)) return f;
        try { return Path.GetFullPath(f.Replace('/', Path.DirectorySeparatorChar)); } catch { return f; }
    }

    public void Send(string command, Action<string, MiTuple>? callback = null, bool quiet = false)
    {
        if (HasExited && !command.StartsWith("-gdb-exit")) return;
        int t = _token++;
        if (callback != null) _pending[t] = callback;
        if (quiet) _quiet.Add(t);
        try { _proc.StandardInput.WriteLine($"{t}{command}"); } catch { }
    }

    public static string MiQuote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    public void Initialize()
    {
        Send("-gdb-set new-console on");
        Send("-gdb-set print pretty on");
        Send("-enable-pretty-printing");
        Send("-gdb-set charset UTF-8");
        Send("-gdb-set print elements 200");
    }

    static string Key(string file, int line) => $"{NormalizePath(file)}:{line}";

    /// <summary>插入断点；condition 非空时为条件断点（-break-insert -c）。</summary>
    public void InsertBreakpoint(string file, int line, string? condition = null, Action<bool, string>? done = null)
    {
        var key = Key(file, line);
        if (_bpNumbers.ContainsKey(key)) { SetCondition(file, line, condition); done?.Invoke(true, ""); return; }
        var cond = string.IsNullOrWhiteSpace(condition) ? "" : $"-c {MiQuote(condition.Trim())} ";
        Send($"-break-insert {cond}{MiQuote(file.Replace('\\', '/') + ":" + line)}", (cls, r) =>
        {
            if (cls == "done" && r.Tuple("bkpt") is { } b) _bpNumbers[key] = int.TryParse(b.Str("number"), out var n) ? n : 0;
            done?.Invoke(cls == "done", r.Str("msg"));
        });
    }

    public void SetCondition(string file, int line, string? condition)
    {
        if (_bpNumbers.TryGetValue(Key(file, line), out var n) && n > 0)
            Send($"-break-condition {n} {condition?.Trim() ?? ""}".TrimEnd());
    }

    public void DeleteBreakpoint(string file, int line)
    {
        if (_bpNumbers.Remove(Key(file, line), out var n) && n > 0) Send($"-break-delete {n}");
    }

    public int BreakpointCount => _bpNumbers.Count;

    public void Run() => Send("-exec-run");
    public void Continue() { if (!IsRunning) Send("-exec-continue"); }
    public void StepOver() { if (!IsRunning) Send("-exec-next"); }
    public void StepInto() { if (!IsRunning) Send("-exec-step"); }
    public void StepOut() { if (!IsRunning) Send("-exec-finish"); }
    public void StepInstruction() { if (!IsRunning) Send("-exec-next-instruction"); }
    public void RunToCursor(string file, int line) { if (!IsRunning) Send($"-exec-until {MiQuote(file.Replace('\\', '/') + ":" + line)}"); }
    public void SelectFrame(int level, Action done) => Send($"-stack-select-frame {level}", (_, _) => done());

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool DebugBreakProcess(IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);

    /// <summary>暂停正在运行的程序（Windows 上 gdb 不支持 -exec-interrupt 打断控制台程序，改用 DebugBreakProcess）。</summary>
    public bool Pause()
    {
        if (!IsRunning || InferiorPid <= 0) return false;
        var h = OpenProcess(0x1F0FFF, false, InferiorPid);
        if (h == IntPtr.Zero) return false;
        try
        {
            _pausing = true;
            if (!DebugBreakProcess(h)) { _pausing = false; return false; }
            return true;
        }
        finally { CloseHandle(h); }
    }

    public void ListFrames(Action<List<StackFrameInfo>> done)
    {
        Send("-stack-list-frames", (cls, r) =>
        {
            var list = new List<StackFrameInfo>();
            foreach (var o in r.List("stack"))
            {
                if (o is not MiTuple f) continue;
                int.TryParse(f.Str("level"), out var lv);
                int.TryParse(f.Str("line"), out var ln);
                var file = f.Str("fullname");
                if (file == "") file = f.Str("file");
                list.Add(new StackFrameInfo { Level = lv, Function = f.Str("func"), File = NormalizePath(file), Line = ln, Address = f.Str("addr") });
            }
            done(list);
        });
    }

    public void ListLocals(Action<List<VariableInfo>> done)
    {
        Send("-stack-list-variables --simple-values", (cls, r) =>
        {
            var list = new List<VariableInfo>();
            foreach (var o in r.List("variables"))
            {
                if (o is not MiTuple v) continue;
                list.Add(new VariableInfo { Name = v.Str("name"), Type = v.Str("type"), Value = v.Str("value") });
            }
            // 复合类型没有 value，逐个求值
            var missing = list.Where(v => v.Value == "").Take(40).ToList();
            if (missing.Count == 0) { done(list); return; }
            int left = missing.Count;
            foreach (var v in missing)
            {
                Evaluate(v.Name, val =>
                {
                    v.Value = Compact(val);
                    if (--left == 0) done(list);
                });
            }
        });
    }

    public static string Compact(string v) => System.Text.RegularExpressions.Regex.Replace(v.Replace("\n", " "), @"\s{2,}", " ");

    public void Evaluate(string expr, Action<string> done, bool quiet = false)
    {
        Send($"-data-evaluate-expression {MiQuote(expr)}", (cls, r) =>
            done(cls == "done" ? r.Str("value") : "<" + r.Str("msg") + ">"), quiet);
    }

    /// <summary>读取通用寄存器（与上次相比变化的标记 Changed）。</summary>
    public void ListRegisters(Action<List<RegisterInfo>> done)
    {
        void Values()
        {
            Send("-data-list-register-values --skip-unavailable x", (cls, r) =>
            {
                var list = new List<RegisterInfo>();
                var now = new Dictionary<string, string>();
                foreach (var o in r.List("register-values"))
                {
                    if (o is not MiTuple t || !int.TryParse(t.Str("number"), out var n)) continue;
                    if (_regNames == null || n >= _regNames.Count || _regNames[n] == "") continue;
                    var name = _regNames[n];
                    var val = t.Str("value");
                    if (val.StartsWith("{")) continue; // 向量寄存器
                    now[name] = val;
                    list.Add(new RegisterInfo { Name = name, Value = val, Changed = _lastRegs.TryGetValue(name, out var old) && old != val });
                }
                _lastRegs = now;
                done(list);
            }, quiet: true);
        }
        if (_regNames != null) { Values(); return; }
        Send("-data-list-register-names", (cls, r) =>
        {
            _regNames = r.List("register-names").Select(o => o as string ?? "").ToList();
            Values();
        }, quiet: true);
    }

    /// <summary>反汇编当前函数（-data-disassemble -a $pc）。</summary>
    public void Disassemble(Action<List<AsmLine>> done)
    {
        Send("-data-evaluate-expression $pc", (c0, r0) =>
        {
            var pcText = r0.Str("value");
            var pc = ParseAddress(pcText);
            void Parse(string cls, MiTuple r)
            {
                var list = new List<AsmLine>();
                foreach (var o in r.List("asm_insns"))
                {
                    if (o is not MiTuple t) continue;
                    var addr = t.Str("address");
                    var loc = t.Str("func-name") is { Length: > 0 } fn ? $"<{fn}+{t.Str("offset")}>" : "";
                    list.Add(new AsmLine { Address = addr, Location = loc, Instruction = t.Str("inst"), IsCurrent = pc != 0 && ParseAddress(addr) == pc });
                }
                done(list);
            }
            Send("-data-disassemble -a $pc -- 0", (cls, r) =>
            {
                if (cls == "done") Parse(cls, r);
                else Send("-data-disassemble -s $pc -e \"$pc + 160\" -- 0", Parse, quiet: true);
            }, quiet: true);
        }, quiet: true);
    }

    static ulong ParseAddress(string s)
    {
        var tok = s.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(x => x.StartsWith("0x")) ?? "";
        try { return tok.Length > 2 ? Convert.ToUInt64(tok[2..], 16) : 0; } catch { return 0; }
    }

    /// <summary>读取内存并格式化为十六进制 + ASCII。address 可以是表达式（如 &a、arr、p）。</summary>
    public void ReadMemory(string address, int count, Action<string> done)
    {
        Send($"-data-read-memory-bytes {MiQuote(address)} {count}", (cls, r) =>
        {
            if (cls != "done") { done("读取失败：" + r.Str("msg")); return; }
            var sb = new StringBuilder();
            foreach (var o in r.List("memory"))
            {
                if (o is not MiTuple t) continue;
                ulong begin = ParseAddress(t.Str("begin"));
                var hex = t.Str("contents");
                var bytes = new byte[hex.Length / 2];
                for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
                sb.Append(FormatHexDump(begin, bytes));
            }
            done(sb.Length == 0 ? "（没有数据）" : sb.ToString());
        }, quiet: true);
    }

    public static string FormatHexDump(ulong begin, byte[] bytes)
    {
        var sb = new StringBuilder();
        for (int off = 0; off < bytes.Length; off += 16)
        {
            sb.Append($"0x{begin + (ulong)off:x12}  ");
            for (int j = 0; j < 16; j++)
            {
                if (off + j < bytes.Length) sb.Append($"{bytes[off + j]:x2} ");
                else sb.Append("   ");
                if (j == 7) sb.Append(' ');
            }
            sb.Append(' ');
            for (int j = 0; j < 16 && off + j < bytes.Length; j++)
            {
                byte b = bytes[off + j];
                sb.Append(b >= 0x20 && b < 0x7F ? (char)b : '.');
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public void Stop()
    {
        try
        {
            if (!_proc.HasExited)
            {
                Send("-gdb-exit");
                if (!_proc.WaitForExit(800)) _proc.Kill(true);
            }
        }
        catch { }
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
        _proc.Dispose();
    }
}
