using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CppForge.CodeModel;
using CppForge.Models;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Folding;

namespace CppForge.Editor;

/// <summary>一个打开的源文件：编辑器 + 标签页 + 断点等状态。</summary>
public sealed class EditorTab
{
    static int _untitled;

    public TextEditor Editor { get; }
    public TabItem Tab { get; }
    public string? FilePath { get; private set; }
    public Encoding FileEncoding { get; set; } = new UTF8Encoding(false);
    public string DisplayName { get; private set; }
    public bool IsModified { get; private set; }
    public int DebugLine { get; set; }
    public Dictionary<int, bool> ErrorLines { get; } = new(); // 行号 -> 是否错误(否则警告)

    sealed class BpAnchor
    {
        public TextAnchor Anchor = null!;
        public string Condition = "";
    }

    readonly List<BpAnchor> _breakpoints = new();
    readonly List<TextAnchor> _bookmarks = new();
    readonly CodeEngine _engine;
    readonly MarkStore _store;
    OverloadInsightWindow? _insight;
    readonly SignatureProvider _sigProvider = new();
    ToolTip? _hoverTip;
    string _lastSyncedMarks = "";
    readonly FoldingManager _folding;
    readonly BraceFoldingStrategy _foldStrategy = new();
    readonly DispatcherTimer _timer;
    readonly BracketHighlightRenderer _bracket;
    readonly LineMarkRenderer _marks;
    readonly BreakpointMargin _margin;
    readonly CppIndentationStrategy _indent;
    readonly TextBlock _title = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _dot = new() { Text = " ●", VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    CompletionWindow? _completion;
    HashSet<string> _docWords = new();
    AppSettings _settings;

    public event Action<EditorTab>? CloseRequested;
    public event Action<EditorTab>? StateChanged;
    public event Action<EditorTab, int, bool>? BreakpointToggled;
    public event Action<EditorTab>? CaretMoved;
    /// <summary>编辑器/断点栏的命令：gotoDef, gotoDecl, rename, format, watch, bookmark, breakpoint, bpcondition。参数为行号（无则 0）。</summary>
    public event Action<EditorTab, string, int>? CommandRequested;
    /// <summary>Ctrl+单击：请求跳转到 offset 处符号的定义。</summary>
    public event Action<EditorTab, int>? NavigateRequested;
    /// <summary>调试时悬停：请求对表达式求值，回调显示结果。</summary>
    public event Action<EditorTab, string, Action<string>>? HoverEvalRequested;
    /// <summary>后台重新解析完成（用于刷新结构面板、TODO）。</summary>
    public event Action<EditorTab>? Reparsed;
    public event Action<EditorTab>? MarksChanged;
    public Func<bool>? IsDebugging { get; set; }
    public FileIndex? LastIndex { get; private set; }

    public EditorTab(AppSettings settings, string? path, CodeEngine engine, MarkStore store)
    {
        _settings = settings;
        _engine = engine;
        _store = store;
        Editor = new TextEditor
        {
            ShowLineNumbers = true,
            FontFamily = new FontFamily(settings.FontFamily),
            FontSize = settings.FontSize,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(4, 2, 0, 0),
        };
        Editor.Options.HighlightCurrentLine = true;
        Editor.Options.EnableRectangularSelection = true;
        Editor.Options.EnableHyperlinks = false;
        Editor.Options.EnableEmailHyperlinks = false;
        Editor.Options.AllowScrollBelowDocument = true;
        Editor.Options.CutCopyWholeLine = true;
        _indent = new CppIndentationStrategy(IndentUnit);
        Editor.TextArea.IndentationStrategy = _indent;

        _margin = new BreakpointMargin(this);
        Editor.TextArea.LeftMargins.Insert(0, _margin);
        _folding = FoldingManager.Install(Editor.TextArea);
        _bracket = new BracketHighlightRenderer(Editor.TextArea.TextView);
        _marks = new LineMarkRenderer(this);
        Editor.TextArea.TextView.BackgroundRenderers.Add(_marks);
        Editor.TextArea.TextView.BackgroundRenderers.Add(_bracket);

        if (path != null && File.Exists(path))
        {
            FilePath = Path.GetFullPath(path);
            var (text, enc) = ReadFile(FilePath);
            FileEncoding = enc;
            Editor.Document.Text = text;
            DisplayName = Path.GetFileName(FilePath);
        }
        else
        {
            DisplayName = $"未命名{++_untitled}.cpp";
        }
        Editor.Document.UndoStack.ClearAll();
        Editor.Document.UndoStack.MarkAsOriginalFile();

        Editor.Document.TextChanged += (_, _) =>
        {
            SetModified(!Editor.Document.UndoStack.IsOriginalFile);
            if (ErrorLines.Count > 0) { ErrorLines.Clear(); Editor.TextArea.TextView.InvalidateLayer(_marks.Layer); }
            _timer!.Stop();
            _timer.Start();
        };
        Editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            _bracket.Update(Editor.Document, Editor.CaretOffset);
            if (_insight != null) UpdateSignature();
            CaretMoved?.Invoke(this);
        };
        Editor.TextArea.TextEntering += OnTextEntering;
        Editor.TextArea.TextEntered += OnTextEntered;
        Editor.TextArea.PreviewKeyDown += OnPreviewKeyDown;
        Editor.TextArea.PreviewMouseLeftButtonDown += OnPreviewMouseDown;
        Editor.TextArea.TextView.MouseHover += OnMouseHover;
        Editor.TextArea.TextView.MouseHoverStopped += (_, _) => CloseHoverTip();
        Editor.TextArea.TextView.MouseMove += (_, _) => Editor.TextArea.TextView.Cursor = Keyboard.Modifiers == ModifierKeys.Control && _settings.CtrlClickNavigate ? Cursors.Hand : null;
        Editor.ContextMenu = BuildContextMenu();
        RestoreMarks();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => { _timer.Stop(); RefreshBackground(); SyncMarks(); };
        RefreshBackground();

        Tab = new TabItem { Content = Editor, Header = BuildHeader(), Tag = this };
        if (Application.Current.TryFindResource("DocTab") is Style st) Tab.Style = st;
        ApplySettings(settings);
    }

    object BuildHeader()
    {
        var icon = new TextBlock
        {
            Text = "\uE943",
            FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
            FontSize = 12,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        var close = new Button { Content = "\uE711", ToolTip = "关闭 (Ctrl+W)" };
        close.SetResourceReference(FrameworkElement.StyleProperty, "TabCloseButton");
        close.Click += (_, _) => CloseRequested?.Invoke(this);
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent };
        panel.Children.Add(icon);
        panel.Children.Add(_title);
        panel.Children.Add(_dot);
        panel.Children.Add(close);
        panel.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) CloseRequested?.Invoke(this); };
        UpdateHeader();
        return panel;
    }

    void UpdateHeader()
    {
        _title.Text = DisplayName;
        _dot.Visibility = IsModified ? Visibility.Visible : Visibility.Collapsed;
        Tab?.SetValue(FrameworkElement.ToolTipProperty, FilePath ?? DisplayName);
    }

    void SetModified(bool m)
    {
        if (IsModified == m) return;
        IsModified = m;
        UpdateHeader();
        StateChanged?.Invoke(this);
    }

    string IndentUnit() => _settings.UseSpaces ? new string(' ', Math.Max(1, _settings.TabSize)) : "\t";

    public void ApplySettings(AppSettings s)
    {
        _settings = s;
        Editor.FontFamily = new FontFamily(s.FontFamily);
        Editor.FontSize = s.FontSize;
        Editor.WordWrap = s.WordWrap;
        Editor.Options.IndentationSize = Math.Max(1, s.TabSize);
        Editor.Options.ShowSpaces = Editor.Options.ShowTabs = s.ShowWhitespace;
        Editor.Options.ConvertTabsToSpaces = s.UseSpaces;
        Editor.SyntaxHighlighting = HighlightingLoader2.Get(s.Theme == "Light" ? "Light" : "Dark");
        Brush R(string key) => (Brush)Application.Current.FindResource(key);
        Editor.Background = R("Bg.Editor");
        Editor.Foreground = R("Fg.Main");
        Editor.LineNumbersForeground = R("Fg.LineNumber");
        Editor.TextArea.TextView.CurrentLineBackground = R("Bg.CurrentLine");
        Editor.TextArea.TextView.CurrentLineBorder = new Pen(R("Border.Main"), 1);
        Editor.TextArea.SelectionBrush = R("Bg.Selection");
        Editor.TextArea.SelectionBorder = null;
        Editor.TextArea.SelectionForeground = null;
        Editor.TextArea.Caret.CaretBrush = R("Accent");
        _bracket.Background = R("Bg.Bracket");
        _marks.DebugBrush = R("Bg.DebugLine");
        _margin.BreakBrush = R("Breakpoint");
        _margin.BookmarkBrush = R("Accent");
        foreach (var fm in Editor.TextArea.LeftMargins.OfType<FoldingMargin>())
        {
            fm.FoldingMarkerBrush = R("Fg.LineNumber");
            fm.FoldingMarkerBackgroundBrush = R("Bg.Editor");
            fm.SelectedFoldingMarkerBrush = R("Accent");
            fm.SelectedFoldingMarkerBackgroundBrush = R("Bg.Editor");
        }
        Editor.TextArea.TextView.Redraw();
        _margin.InvalidateVisual();
    }

    // ---------- 文件 ----------

    public static (string, Encoding) ReadFile(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return (Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), new UTF8Encoding(true));
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return (Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2), Encoding.Unicode);
        try
        {
            var strict = new UTF8Encoding(false, true);
            return (strict.GetString(bytes), new UTF8Encoding(false));
        }
        catch (DecoderFallbackException)
        {
            var gbk = Encoding.GetEncoding(936);
            return (gbk.GetString(bytes), gbk);
        }
    }

    public string EncodingName => FileEncoding.CodePage switch
    {
        936 => "GBK",
        1200 => "UTF-16 LE",
        _ => FileEncoding.GetPreamble().Length > 0 ? "UTF-8 BOM" : "UTF-8",
    };

    public void SaveAs(string path)
    {
        var text = Editor.Document.Text;
        if (FileEncoding is UTF8Encoding u8 && u8.GetPreamble().Length > 0)
            File.WriteAllText(path, text, new UTF8Encoding(true));
        else if (FileEncoding is UTF8Encoding)
            File.WriteAllText(path, text, new UTF8Encoding(false));
        else
            File.WriteAllText(path, text, FileEncoding);
        bool renamed = !string.Equals(FilePath, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
        FilePath = Path.GetFullPath(path);
        DisplayName = Path.GetFileName(FilePath);
        Editor.Document.UndoStack.MarkAsOriginalFile();
        IsModified = false;
        UpdateHeader();
        if (renamed) _lastSyncedMarks = "";
        SyncMarks();
        StateChanged?.Invoke(this);
    }

    public void ReloadFromDisk()
    {
        if (FilePath == null || !File.Exists(FilePath)) return;
        var (text, enc) = ReadFile(FilePath);
        FileEncoding = enc;
        Editor.Document.Text = text;
        Editor.Document.UndoStack.MarkAsOriginalFile();
        SetModified(false);
    }

    // ---------- 断点与书签 ----------

    public List<(int Line, string Condition)> BreakpointInfos()
    {
        _breakpoints.RemoveAll(a => a.Anchor.IsDeleted);
        return _breakpoints.Select(a => (a.Anchor.Line, a.Condition)).ToList();
    }

    public HashSet<int> BreakpointLines() => BreakpointInfos().Select(b => b.Line).ToHashSet();

    public HashSet<int> BookmarkLines()
    {
        _bookmarks.RemoveAll(a => a.IsDeleted);
        return _bookmarks.Select(a => a.Line).ToHashSet();
    }

    TextAnchor MakeAnchor(int line)
    {
        var anchor = Editor.Document.CreateAnchor(Editor.Document.GetLineByNumber(line).Offset);
        anchor.MovementType = AnchorMovementType.AfterInsertion;
        anchor.SurviveDeletion = false;
        return anchor;
    }

    public void ToggleBreakpoint(int line)
    {
        if (line < 1 || line > Editor.Document.LineCount) return;
        _breakpoints.RemoveAll(a => a.Anchor.IsDeleted);
        var existing = _breakpoints.Where(a => a.Anchor.Line == line).ToList();
        bool added;
        if (existing.Count > 0)
        {
            foreach (var a in existing) _breakpoints.Remove(a);
            added = false;
        }
        else
        {
            _breakpoints.Add(new BpAnchor { Anchor = MakeAnchor(line) });
            added = true;
        }
        _margin.InvalidateVisual();
        SyncMarks();
        BreakpointToggled?.Invoke(this, line, added);
    }

    public string BreakpointCondition(int line) => _breakpoints.FirstOrDefault(b => !b.Anchor.IsDeleted && b.Anchor.Line == line)?.Condition ?? "";

    /// <summary>设置断点条件（没有断点时会新建）。返回 true 表示新建了断点。</summary>
    public bool SetBreakpointCondition(int line, string condition)
    {
        if (line < 1 || line > Editor.Document.LineCount) return false;
        var bp = _breakpoints.FirstOrDefault(b => !b.Anchor.IsDeleted && b.Anchor.Line == line);
        bool created = bp == null;
        if (bp == null) { bp = new BpAnchor { Anchor = MakeAnchor(line) }; _breakpoints.Add(bp); }
        bp.Condition = condition.Trim();
        _margin.InvalidateVisual();
        SyncMarks();
        return created;
    }

    public void ClearBreakpoints()
    {
        foreach (var l in BreakpointLines()) BreakpointToggled?.Invoke(this, l, false);
        _breakpoints.Clear();
        _margin.InvalidateVisual();
        SyncMarks();
    }

    public void ToggleBookmark(int line)
    {
        if (line < 1 || line > Editor.Document.LineCount) return;
        _bookmarks.RemoveAll(a => a.IsDeleted);
        var existing = _bookmarks.Where(a => a.Line == line).ToList();
        if (existing.Count > 0) foreach (var a in existing) _bookmarks.Remove(a);
        else _bookmarks.Add(MakeAnchor(line));
        _margin.InvalidateVisual();
        SyncMarks();
    }

    public void ClearBookmarks()
    {
        _bookmarks.Clear();
        _margin.InvalidateVisual();
        SyncMarks();
    }

    /// <summary>跳到下一个/上一个书签，返回是否找到。</summary>
    public bool GotoBookmark(bool forward)
    {
        var lines = BookmarkLines().OrderBy(x => x).ToList();
        if (lines.Count == 0) return false;
        int cur = Editor.TextArea.Caret.Line;
        int target = forward ? lines.FirstOrDefault(l => l > cur, lines[0]) : lines.LastOrDefault(l => l < cur, lines[^1]);
        GoTo(target);
        return true;
    }

    void RestoreMarks()
    {
        if (FilePath == null) return;
        var m = _store.Peek(FilePath);
        if (m == null) return;
        int count = Editor.Document.LineCount;
        foreach (var b in m.Breakpoints.Where(b => b.Line >= 1 && b.Line <= count))
            if (!_breakpoints.Any(x => x.Anchor.Line == b.Line)) _breakpoints.Add(new BpAnchor { Anchor = MakeAnchor(b.Line), Condition = b.Condition });
        foreach (var l in m.Bookmarks.Where(l => l >= 1 && l <= count).Distinct())
            _bookmarks.Add(MakeAnchor(l));
        _lastSyncedMarks = MarksSignature();
    }

    string MarksSignature() =>
        FilePath + "|" + string.Join(",", BreakpointInfos().OrderBy(b => b.Line).Select(b => $"{b.Line}:{b.Condition}")) + "|" + string.Join(",", BookmarkLines().OrderBy(x => x));

    /// <summary>把断点/书签（行号会随编辑移动）写回 MarkStore。</summary>
    public void SyncMarks()
    {
        if (FilePath == null) return;
        var sig = MarksSignature();
        if (sig == _lastSyncedMarks) return;
        _lastSyncedMarks = sig;
        var fm = _store.For(FilePath);
        fm.Breakpoints = BreakpointInfos().OrderBy(b => b.Line).Select(b => new BreakpointMark { Line = b.Line, Condition = b.Condition }).ToList();
        fm.Bookmarks = BookmarkLines().OrderBy(x => x).ToList();
        _store.Save();
        MarksChanged?.Invoke(this);
    }

    public void RequestCommand(string cmd, int line) => CommandRequested?.Invoke(this, cmd, line);

    public void SetDebugLine(int line)
    {
        DebugLine = line;
        _margin.InvalidateVisual();
        Editor.TextArea.TextView.InvalidateLayer(_marks.Layer);
    }

    public void SetProblemLines(IEnumerable<(int line, bool error)> lines)
    {
        ErrorLines.Clear();
        foreach (var (l, e) in lines)
            if (!ErrorLines.TryGetValue(l, out var cur) || (!cur && e)) ErrorLines[l] = e;
        Editor.TextArea.TextView.InvalidateLayer(_marks.Layer);
    }

    public void GoTo(int line, int column = 1)
    {
        if (Editor.Document.LineCount == 0) return;
        line = Math.Clamp(line, 1, Editor.Document.LineCount);
        var dl = Editor.Document.GetLineByNumber(line);
        Editor.CaretOffset = dl.Offset + Math.Clamp(column - 1, 0, dl.Length);
        Editor.ScrollTo(line, column);
        Editor.TextArea.Caret.BringCaretToView();
        Editor.Focus();
    }

    // ---------- 后台：折叠 + 补全词表 ----------

    static readonly Regex Ident = new(@"\b[A-Za-z_][A-Za-z0-9_]{2,}\b", RegexOptions.Compiled);

    public string EnginePath => FilePath ?? Path.Combine(Path.GetTempPath(), DisplayName);

    void RefreshBackground()
    {
        try { _foldStrategy.UpdateFoldings(_folding, Editor.Document); } catch { }
        var text = Editor.Document.Text;
        if (text.Length < 2_000_000)
        {
            _docWords = Ident.Matches(text).Select(m => m.Value).ToHashSet();
            try { LastIndex = _engine.ParseCurrent(EnginePath, text); } catch { LastIndex = null; }
            Reparsed?.Invoke(this);
        }
    }

    /// <summary>立即重新解析（例如切换标签时）。</summary>
    public FileIndex? Reparse()
    {
        RefreshBackground();
        return LastIndex;
    }

    // ---------- 输入辅助 ----------

    char CharAt(int offset) => offset >= 0 && offset < Editor.Document.TextLength ? Editor.Document.GetCharAt(offset) : '\0';

    static readonly string Pairs = "()[]{}\"\"''";

    void OnTextEntering(object? sender, TextCompositionEventArgs e)
    {
        if (e.Text.Length != 1) return;
        char c = e.Text[0];
        var doc = Editor.Document;
        int caret = Editor.CaretOffset;
        char next = CharAt(caret), prev = CharAt(caret - 1);

        // 跳过已存在的右括号/引号
        if ((c == ')' || c == ']' || c == '}' || c == '"' || c == '\'') && next == c && Editor.SelectionLength == 0)
        {
            Editor.CaretOffset = caret + 1;
            e.Handled = true;
            return;
        }

        int pi = Pairs.IndexOf(c);
        if (pi >= 0 && pi % 2 == 0)
        {
            char close = Pairs[pi + 1];
            if (Editor.SelectionLength > 0 && c != '\'')
            {
                var sel = Editor.SelectedText;
                int start = Editor.SelectionStart;
                doc.Replace(start, Editor.SelectionLength, c + sel + close);
                Editor.Select(start + 1, sel.Length);
                e.Handled = true;
                return;
            }
            bool nextOk = next == '\0' || char.IsWhiteSpace(next) || ")]};,".Contains(next);
            if ((c == '"' || c == '\'') && (char.IsLetterOrDigit(prev) || prev == '\\' || prev == c)) nextOk = false;
            if (c == '\'' && IsInLineComment(caret)) nextOk = false;
            if (nextOk)
            {
                doc.Insert(caret, c.ToString() + close);
                Editor.CaretOffset = caret + 1;
                e.Handled = true;
            }
        }
    }

    bool IsInLineComment(int offset)
    {
        var line = Editor.Document.GetLineByOffset(offset);
        var text = Editor.Document.GetText(line.Offset, offset - line.Offset);
        return text.Contains("//");
    }

    void OnTextEntered(object? sender, TextCompositionEventArgs e)
    {
        if (e.Text.Length != 1) return;
        char c = e.Text[0];
        if (c == '}')
        {
            var line = Editor.Document.GetLineByOffset(Editor.CaretOffset);
            var text = Editor.Document.GetText(line);
            if (text.Trim() == "}")
            {
                int open = MatchOpenBrace(Editor.CaretOffset - 1);
                if (open >= 0)
                {
                    var openLine = Editor.Document.GetLineByOffset(open);
                    var indent = CppIndentationStrategy.LeadingWhitespace(Editor.Document.GetText(openLine));
                    var cur = CppIndentationStrategy.LeadingWhitespace(text);
                    Editor.Document.Replace(line.Offset, cur.Length, indent);
                }
            }
        }
        int caret = Editor.CaretOffset;
        if (_settings.AutoComplete && (char.IsLetter(c) || c == '_') && _completion == null)
            TryShowCompletion();
        else if (_settings.MemberCompletion && _completion == null &&
                 ((c == '.' && !char.IsDigit(CharAt(caret - 2))) || (c == '>' && CharAt(caret - 2) == '-') || (c == ':' && CharAt(caret - 2) == ':')))
            TryShowCompletion(true, memberOnly: true);
        if (_settings.ParameterTips)
        {
            if (c == '(' || c == ',') ShowSignature();
            else if (c == ')' && _insight != null) UpdateSignature();
        }
    }

    int MatchOpenBrace(int closeOffset)
    {
        int depth = 0;
        for (int i = closeOffset; i >= 0; i--)
        {
            char ch = Editor.Document.GetCharAt(i);
            if (ch == '}') depth++;
            else if (ch == '{' && --depth == 0) return i;
        }
        return -1;
    }

    static (string glyph, string brush, string label, double prio) KindLook(EntryKind k) => k switch
    {
        EntryKind.Local => ("\uE8AC", "Msg.Note", "局部", 4),
        EntryKind.Field => ("\uE8EC", "Msg.Note", "成员", 3.5),
        EntryKind.Method => ("\uE8F1", "Accent", "方法", 3.5),
        EntryKind.Function => ("\uE8F1", "Accent", "函数", 3),
        EntryKind.Variable => ("\uE8EC", "Msg.Note", "变量", 3),
        EntryKind.Class => ("\uE8FD", "Msg.Warning", "类型", 2.5),
        EntryKind.Type => ("\uE8FD", "Msg.Warning", "类型", 2.5),
        EntryKind.Enum => ("\uE8FD", "Msg.Warning", "枚举", 2.5),
        EntryKind.EnumValue => ("\uE8EC", "Msg.Ok", "枚举值", 3),
        EntryKind.Macro => ("\uE943", "Msg.Error", "宏", 2),
        EntryKind.Namespace => ("\uE8B7", "Fg.Dim", "命名空间", 2),
        EntryKind.Snippet => ("\uE8A5", "Fg.Dim", "片段", 2),
        _ => ("\uE8A5", "Fg.Dim", "关键字", 1),
    };

    public void TryShowCompletion(bool force = false, bool memberOnly = false)
    {
        int caret = Editor.CaretOffset;
        int start = caret;
        while (start > 0 && (char.IsLetterOrDigit(CharAt(start - 1)) || CharAt(start - 1) == '_')) start--;
        var prefix = Editor.Document.GetText(start, caret - start);
        if (prefix.Length > 0 && char.IsDigit(prefix[0])) return;
        var text = Editor.Document.Text;
        if (CppLexer.IsInCommentOrString(text, Math.Max(0, start - 1)) && CppLexer.IsInCommentOrString(text, caret)) return;
        var line = Editor.Document.GetLineByOffset(caret);
        var before = Editor.Document.GetText(line.Offset, start - line.Offset);
        bool inPreproc = before.TrimStart().StartsWith('#');
        if (!force && prefix.Length < 2)
        {
            // 非成员上下文且前缀太短时不必解析
            var t = before.TrimEnd();
            if (!(t.EndsWith('.') || t.EndsWith("->") || t.EndsWith("::"))) return;
        }

        var items = new List<CompletionItem>();
        bool member = false;
        if (_settings.MemberCompletion && !inPreproc)
        {
            List<CompletionEntry> entries;
            try { entries = _engine.Complete(EnginePath, text, caret, out start, out member); }
            catch { entries = new List<CompletionEntry>(); }
            foreach (var e in entries.Take(400))
            {
                var (g, b, label, prio) = KindLook(e.Kind);
                items.Add(new CompletionItem(e.Text, label, e.Insert, string.IsNullOrEmpty(e.Description) ? label : e.Description + "\n" + label, g, b, prio));
            }
            prefix = Editor.Document.GetText(start, caret - start);
        }
        if (memberOnly && !member) return;
        if (!member)
        {
            if (!force && prefix.Length < 2) return;
            var seen = items.Select(i => i.Text).ToHashSet();
            foreach (var sn in _settings.Snippets)
                if (sn.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    items.Insert(0, new CompletionItem(sn.Name, "片段", sn.Body, sn.Description, "\uE8A5", "Fg.Dim", 5));
            foreach (var k in CppWords.Keywords)
                if (k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && k != prefix && seen.Add(k)) items.Add(new CompletionItem(k, "关键字", null, "关键字", "\uE943", "Fg.Dim", 1));
            foreach (var w in _docWords.OrderBy(x => x))
                if (w.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && w != prefix && seen.Add(w)) items.Add(new CompletionItem(w, "文本", null, "当前文件中的标识符", "\uE8A5", "Fg.Dim", 0));
        }
        if (items.Count == 0) return;

        _completion = new CompletionWindow(Editor.TextArea)
        {
            StartOffset = start,
            CloseWhenCaretAtBeginning = !member,
            CloseAutomatically = true,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            BorderThickness = new Thickness(1),
            MinWidth = 280,
        };
        _completion.SetResourceReference(Control.BackgroundProperty, "Bg.Menu");
        _completion.SetResourceReference(Control.ForegroundProperty, "Fg.Main");
        _completion.SetResourceReference(Control.BorderBrushProperty, "Border.Main");
        _completion.CompletionList.ListBox.SetResourceReference(Control.ForegroundProperty, "Fg.Main");
        _completion.CompletionList.ListBox.Background = Brushes.Transparent;
        _completion.CompletionList.ListBox.BorderThickness = new Thickness(0);
        foreach (var it in items.OrderByDescending(i => i.Priority).ThenBy(i => i.Text, StringComparer.OrdinalIgnoreCase).Take(400))
            _completion.CompletionList.CompletionData.Add(it);
        _completion.Closed += (_, _) => _completion = null;
        _completion.Show();
        if (prefix.Length > 0) _completion.CompletionList.SelectItem(prefix);
    }

    // ---------- 参数提示 ----------

    public void ShowSignature()
    {
        SignatureHelp? help;
        try { help = _engine.Signatures(EnginePath, Editor.Document.Text, Editor.CaretOffset); } catch { help = null; }
        if (help == null || help.Signatures.Count == 0) { _insight?.Close(); return; }
        _sigProvider.Update(help.Signatures, help.ArgIndex);
        if (_insight != null) return;
        _insight = new OverloadInsightWindow(Editor.TextArea)
        {
            Provider = _sigProvider,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            BorderThickness = new Thickness(1),
            StartOffset = help.ParenOffset,
        };
        _insight.SetResourceReference(Control.BackgroundProperty, "Bg.Menu");
        _insight.SetResourceReference(Control.ForegroundProperty, "Fg.Main");
        _insight.SetResourceReference(Control.BorderBrushProperty, "Border.Main");
        _insight.Closed += (_, _) => _insight = null;
        _insight.Show();
    }

    void UpdateSignature()
    {
        SignatureHelp? help;
        try { help = _engine.Signatures(EnginePath, Editor.Document.Text, Editor.CaretOffset); } catch { help = null; }
        if (help == null || help.Signatures.Count == 0) { _insight?.Close(); return; }
        _sigProvider.Update(help.Signatures, help.ArgIndex);
    }

    // ---------- 悬停 / Ctrl+单击 ----------

    int? OffsetFromPoint(Point p)
    {
        var pos = Editor.TextArea.TextView.GetPositionFloor(p + Editor.TextArea.TextView.ScrollOffset);
        if (pos == null) return null;
        var line = Editor.Document.GetLineByNumber(pos.Value.Line);
        int col = pos.Value.Column - 1;
        if (col > line.Length) return null;
        return line.Offset + col;
    }

    void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || !_settings.CtrlClickNavigate) return;
        var off = OffsetFromPoint(e.GetPosition(Editor.TextArea.TextView));
        if (off == null) return;
        e.Handled = true;
        NavigateRequested?.Invoke(this, off.Value);
    }

    /// <summary>offset 处的变量表达式（a、p->next、v[i].x），用于调试悬停求值。</summary>
    public string ExpressionAt(int offset)
    {
        var text = Editor.Document.Text;
        int s = offset, e = offset;
        while (e < text.Length && CppLexer.IsIdentChar(text[e])) e++;
        while (s > 0 && CppLexer.IsIdentChar(text[s - 1])) s--;
        if (s == e) return "";
        // 向左扩展成员访问链
        int k = s;
        while (true)
        {
            int j = k;
            if (j >= 1 && text[j - 1] == '.') j -= 1;
            else if (j >= 2 && text[j - 1] == '>' && text[j - 2] == '-') j -= 2;
            else if (j >= 1 && text[j - 1] == ']')
            {
                int depth = 0, m = j - 1;
                for (; m >= 0; m--) { if (text[m] == ']') depth++; else if (text[m] == '[' && --depth == 0) break; else if (text[m] == '\n' || text[m] == ';') { m = -1; break; } }
                if (m < 0) break;
                k = m;
                continue;
            }
            else break;
            int w = j;
            while (w > 0 && CppLexer.IsIdentChar(text[w - 1])) w--;
            if (w == j) break;
            k = w;
        }
        return text[k..e];
    }

    void OnMouseHover(object sender, MouseEventArgs e)
    {
        var off = OffsetFromPoint(e.GetPosition(Editor.TextArea.TextView));
        if (off == null) return;
        var text = Editor.Document.Text;
        if (off.Value >= text.Length || !CppLexer.IsIdentChar(text[off.Value])) return;
        if (IsDebugging?.Invoke() == true && _settings.DebugHoverEval)
        {
            var expr = ExpressionAt(off.Value);
            if (expr.Length == 0 || CppWords.Keywords.Contains(expr)) return;
            HoverEvalRequested?.Invoke(this, expr, v => ShowHoverTip($"{expr} = {v}"));
            e.Handled = true;
            return;
        }
        if (!_settings.HoverInfo || CppLexer.IsInCommentOrString(text, off.Value)) return;
        string? info;
        try { info = _engine.Hover(EnginePath, text, off.Value); } catch { info = null; }
        if (info != null) { ShowHoverTip(info); e.Handled = true; }
    }

    void ShowHoverTip(string content)
    {
        CloseHoverTip();
        var lines = content.Split('\n');
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 640 };
        tb.Inlines.Add(new System.Windows.Documents.Run(lines[0]) { FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI") });
        if (lines.Length > 1)
        {
            var r = new System.Windows.Documents.Run("\n" + string.Join("\n", lines.Skip(1)));
            r.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Fg.Dim");
            tb.Inlines.Add(r);
        }
        _hoverTip = new ToolTip { Content = tb, PlacementTarget = Editor.TextArea.TextView, Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse, IsOpen = true };
    }

    void CloseHoverTip()
    {
        if (_hoverTip != null) { _hoverTip.IsOpen = false; _hoverTip = null; }
    }

    ContextMenu BuildContextMenu()
    {
        var m = new ContextMenu();
        MenuItem Item(string header, string gesture, Action act)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture };
            mi.Click += (_, _) => act();
            return mi;
        }
        int Line() => Editor.TextArea.Caret.Line;
        m.Items.Add(Item("跳转到定义", "Ctrl+单击", () => RequestCommand("gotoDef", 0)));
        m.Items.Add(Item("跳转到声明", "", () => RequestCommand("gotoDecl", 0)));
        m.Items.Add(Item("重命名符号…", "Shift+F6", () => RequestCommand("rename", 0)));
        var watch = Item("添加到监视", "", () => RequestCommand("watch", 0));
        m.Items.Add(watch);
        m.Items.Add(new Separator());
        m.Items.Add(Item("剪切", "Ctrl+X", () => Editor.Cut()));
        m.Items.Add(Item("复制", "Ctrl+C", () => Editor.Copy()));
        m.Items.Add(Item("粘贴", "Ctrl+V", () => Editor.Paste()));
        m.Items.Add(Item("全选", "Ctrl+A", () => Editor.SelectAll()));
        m.Items.Add(new Separator());
        m.Items.Add(Item("注释/取消注释", "Ctrl+/", ToggleComment));
        m.Items.Add(Item("格式化代码", "Ctrl+Shift+A", () => RequestCommand("format", 0)));
        m.Items.Add(new Separator());
        m.Items.Add(Item("切换断点", "F4", () => ToggleBreakpoint(Line())));
        m.Items.Add(Item("断点条件…", "", () => RequestCommand("bpcondition", Line())));
        m.Items.Add(Item("切换书签", "Ctrl+F2", () => ToggleBookmark(Line())));
        m.Opened += (_, _) => watch.Visibility = IsDebugging?.Invoke() == true ? Visibility.Visible : Visibility.Collapsed;
        return m;
    }

    // ---------- 整体替换（格式化）/ 重命名 ----------

    /// <summary>整体替换文本（一次撤销），尽量保持光标所在行列。</summary>
    public void ReplaceAllText(string newText)
    {
        var doc = Editor.Document;
        if (doc.Text == newText) return;
        int line = Editor.TextArea.Caret.Line, col = Editor.TextArea.Caret.Column;
        double scroll = Editor.VerticalOffset;
        doc.BeginUpdate();
        doc.Replace(0, doc.TextLength, newText);
        doc.EndUpdate();
        line = Math.Clamp(line, 1, doc.LineCount);
        var dl = doc.GetLineByNumber(line);
        Editor.CaretOffset = dl.Offset + Math.Min(col - 1, dl.Length);
        Editor.ScrollToVerticalOffset(scroll);
        RestoreMarksAfterReplace();
    }

    void RestoreMarksAfterReplace()
    {
        // 整体替换会删除锚点，按行号重新创建
        if (FilePath == null) return;
        var m = _store.Peek(FilePath);
        _breakpoints.Clear();
        _bookmarks.Clear();
        _lastSyncedMarks = "";
        if (m != null)
        {
            int count = Editor.Document.LineCount;
            foreach (var b in m.Breakpoints.Where(b => b.Line >= 1 && b.Line <= count)) _breakpoints.Add(new BpAnchor { Anchor = MakeAnchor(b.Line), Condition = b.Condition });
            foreach (var l in m.Bookmarks.Where(l => l >= 1 && l <= count).Distinct()) _bookmarks.Add(MakeAnchor(l));
        }
        _lastSyncedMarks = MarksSignature();
        _margin.InvalidateVisual();
    }

    /// <summary>把若干位置上的标识符替换成新名字（一次撤销）。</summary>
    public void ApplyRename(IEnumerable<Token> targets, string newName)
    {
        var doc = Editor.Document;
        doc.BeginUpdate();
        foreach (var t in targets.OrderByDescending(t => t.Offset))
            doc.Replace(t.Offset, t.Text.Length, newName);
        doc.EndUpdate();
    }

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var doc = Editor.Document;
        int caret = Editor.CaretOffset;
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && _completion == null && Editor.SelectionLength == 0)
        {
            if (CharAt(caret - 1) == '{' && CharAt(caret) == '}')
            {
                var line = doc.GetLineByOffset(caret);
                var indent = CppIndentationStrategy.LeadingWhitespace(doc.GetText(line));
                var nl = Environment.NewLine;
                var insert = nl + indent + IndentUnit() + nl + indent;
                doc.Insert(caret, insert);
                Editor.CaretOffset = caret + nl.Length + indent.Length + IndentUnit().Length;
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Back && Keyboard.Modifiers == ModifierKeys.None && Editor.SelectionLength == 0 && caret > 0)
        {
            char p = CharAt(caret - 1), n = CharAt(caret);
            int pi = Pairs.IndexOf(p);
            if (pi >= 0 && pi % 2 == 0 && Pairs[pi + 1] == n)
            {
                doc.Remove(caret - 1, 2);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control)
        {
            TryShowCompletion(true);
            e.Handled = true;
        }
        else if (e.Key == Key.Space && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            ShowSignature();
            e.Handled = true;
        }
    }

    // ---------- 编辑命令 ----------

    public void ToggleComment()
    {
        var doc = Editor.Document;
        int startLine = doc.GetLineByOffset(Editor.SelectionStart).LineNumber;
        int endOffset = Editor.SelectionStart + Editor.SelectionLength;
        var endDl = doc.GetLineByOffset(endOffset);
        int endLine = endDl.LineNumber;
        if (Editor.SelectionLength > 0 && endDl.Offset == endOffset && endLine > startLine) endLine--;
        var lines = Enumerable.Range(startLine, endLine - startLine + 1).Select(doc.GetLineByNumber).ToList();
        bool allCommented = lines.Where(l => doc.GetText(l).Trim().Length > 0).All(l => doc.GetText(l).TrimStart().StartsWith("//"));
        int minIndent = lines.Where(l => doc.GetText(l).Trim().Length > 0)
            .Select(l => CppIndentationStrategy.LeadingWhitespace(doc.GetText(l)).Length).DefaultIfEmpty(0).Min();
        doc.BeginUpdate();
        foreach (var l in lines)
        {
            var t = doc.GetText(l);
            if (t.Trim().Length == 0) continue;
            if (allCommented)
            {
                int i = t.IndexOf("//", StringComparison.Ordinal);
                int len = t.Length > i + 2 && t[i + 2] == ' ' ? 3 : 2;
                doc.Remove(l.Offset + i, len);
            }
            else doc.Insert(l.Offset + minIndent, "// ");
        }
        doc.EndUpdate();
    }

    public void DuplicateLine()
    {
        var doc = Editor.Document;
        var line = doc.GetLineByOffset(Editor.CaretOffset);
        var text = doc.GetText(line);
        int col = Editor.CaretOffset - line.Offset;
        doc.Insert(line.EndOffset, Environment.NewLine + text);
        Editor.CaretOffset = line.NextLine!.Offset + col;
    }

    public void FormatIndent()
    {
        // 简易格式化：按花括号层级重新缩进所有行
        var doc = Editor.Document;
        doc.BeginUpdate();
        int depth = 0;
        for (int n = 1; n <= doc.LineCount; n++)
        {
            var l = doc.GetLineByNumber(n);
            var t = doc.GetText(l);
            var trimmed = t.TrimStart();
            int lineDepth = depth;
            if (trimmed.StartsWith('}')) lineDepth = Math.Max(0, depth - 1);
            var unit = IndentUnit();
            var indent = trimmed.Length == 0 || trimmed.StartsWith('#') ? "" : string.Concat(Enumerable.Repeat(unit, lineDepth));
            var cur = CppIndentationStrategy.LeadingWhitespace(t);
            doc.Replace(l.Offset, cur.Length, indent);
            depth += CountBraces(trimmed);
            if (depth < 0) depth = 0;
        }
        doc.EndUpdate();
    }

    static int CountBraces(string s)
    {
        int d = 0;
        bool inStr = false; char q = '\0';
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (inStr) { if (c == '\\') i++; else if (c == q) inStr = false; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') break;
            if (c == '"' || c == '\'') { inStr = true; q = c; }
            else if (c == '{') d++;
            else if (c == '}') d--;
        }
        return d;
    }
}
