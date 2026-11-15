using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Folding;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using ICSharpCode.AvalonEdit.Indentation;
using ICSharpCode.AvalonEdit.Rendering;

namespace CppForge.Editor;

public static class HighlightingLoader2
{
    static readonly Dictionary<string, IHighlightingDefinition> Cache = new();

    public static IHighlightingDefinition Get(string theme)
    {
        if (Cache.TryGetValue(theme, out var d)) return d;
        var asm = typeof(HighlightingLoader2).Assembly;
        var name = asm.GetManifestResourceNames().First(n => n.EndsWith($"Cpp-{theme}.xshd"));
        using var s = asm.GetManifestResourceStream(name)!;
        using var r = XmlReader.Create(s);
        d = HighlightingLoader.Load(r, HighlightingManager.Instance);
        Cache[theme] = d;
        return d;
    }
}

/// <summary>C/C++ 自动缩进：继承上一行缩进，'{' 之后增加一级。</summary>
public sealed class CppIndentationStrategy : DefaultIndentationStrategy
{
    readonly Func<string> _unit;
    public CppIndentationStrategy(Func<string> unit) => _unit = unit;

    public override void IndentLine(TextDocument document, DocumentLine line)
    {
        var prev = line.PreviousLine;
        if (prev == null) return;
        var prevText = document.GetText(prev);
        var indent = LeadingWhitespace(prevText);
        var trimmed = StripLineComment(prevText).TrimEnd();
        if (trimmed.EndsWith('{') || trimmed.EndsWith('(') || trimmed.EndsWith('[')) indent += _unit();
        else if (IsCaseLabel(trimmed)) indent += _unit();
        var curText = document.GetText(line);
        var curIndent = LeadingWhitespace(curText);
        if (curText.TrimStart().StartsWith('}') && indent.Length > 0)
            indent = Dedent(indent);
        document.Replace(line.Offset, curIndent.Length, indent);
    }

    static bool IsCaseLabel(string t)
    {
        var s = t.TrimStart();
        return (s.StartsWith("case ") || s.StartsWith("default:") || s == "public:" || s == "private:" || s == "protected:") && s.EndsWith(':');
    }

    public string Dedent(string indent)
    {
        var u = _unit();
        if (indent.EndsWith(u)) return indent[..^u.Length];
        if (indent.EndsWith('\t')) return indent[..^1];
        return indent.Length >= 4 ? indent[..^4] : "";
    }

    public static string LeadingWhitespace(string s)
    {
        int i = 0;
        while (i < s.Length && (s[i] == ' ' || s[i] == '\t')) i++;
        return s[..i];
    }

    static string StripLineComment(string s)
    {
        int i = s.IndexOf("//", StringComparison.Ordinal);
        return i >= 0 ? s[..i] : s;
    }
}

/// <summary>按花括号和多行注释折叠。</summary>
public sealed class BraceFoldingStrategy
{
    public void UpdateFoldings(FoldingManager manager, TextDocument document)
    {
        var list = CreateNewFoldings(document);
        manager.UpdateFoldings(list, -1);
    }

    public static List<NewFolding> CreateNewFoldings(ITextSource doc)
    {
        var result = new List<NewFolding>();
        var stack = new Stack<int>();
        var text = doc.Text;
        int n = text.Length;
        for (int i = 0; i < n; i++)
        {
            char c = text[i];
            if (c == '/' && i + 1 < n && text[i + 1] == '/')
            {
                while (i < n && text[i] != '\n') i++;
            }
            else if (c == '/' && i + 1 < n && text[i + 1] == '*')
            {
                int start = i;
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? n : end + 1;
                if (end > 0 && text.IndexOf('\n', start, end - start) >= 0)
                    result.Add(new NewFolding(start, end + 2) { Name = "/* ... */" });
            }
            else if (c == '"' || c == '\'')
            {
                i++;
                while (i < n && text[i] != c && text[i] != '\n')
                {
                    if (text[i] == '\\') i++;
                    i++;
                }
            }
            else if (c == '{') stack.Push(i);
            else if (c == '}' && stack.Count > 0)
            {
                int start = stack.Pop();
                if (text.IndexOf('\n', start, i - start) >= 0)
                    result.Add(new NewFolding(start, i + 1) { Name = "{ ... }" });
            }
        }
        result.Sort((a, b) => a.StartOffset.CompareTo(b.StartOffset));
        return result;
    }
}

/// <summary>括号匹配高亮。</summary>
public sealed class BracketHighlightRenderer : IBackgroundRenderer
{
    readonly TextView _view;
    public int OpenOffset = -1, CloseOffset = -1;
    public Brush Background { get; set; } = new SolidColorBrush(Color.FromArgb(0x50, 0xE8, 0xA3, 0x3D));
    public BracketHighlightRenderer(TextView view) => _view = view;
    public KnownLayer Layer => KnownLayer.Selection;

    public void Update(TextDocument doc, int caret)
    {
        OpenOffset = CloseOffset = -1;
        var r = Find(doc, caret);
        if (r != null) (OpenOffset, CloseOffset) = r.Value;
        _view.InvalidateLayer(Layer);
    }

    const string Open = "([{", Close = ")]}";

    static (int, int)? Find(TextDocument doc, int caret)
    {
        if (doc.TextLength == 0) return null;
        foreach (var pos in new[] { caret - 1, caret })
        {
            if (pos < 0 || pos >= doc.TextLength) continue;
            char c = doc.GetCharAt(pos);
            int oi = Open.IndexOf(c), ci = Close.IndexOf(c);
            if (oi >= 0)
            {
                int m = Scan(doc, pos, +1, c, Close[oi]);
                if (m >= 0) return (pos, m);
            }
            else if (ci >= 0)
            {
                int m = Scan(doc, pos, -1, c, Open[ci]);
                if (m >= 0) return (m, pos);
            }
        }
        return null;
    }

    static int Scan(TextDocument doc, int from, int dir, char self, char other)
    {
        int depth = 0, limit = 200000;
        for (int i = from; i >= 0 && i < doc.TextLength && limit-- > 0; i += dir)
        {
            char c = doc.GetCharAt(i);
            if (c == self) depth++;
            else if (c == other && --depth == 0) return i;
        }
        return -1;
    }

    public void Draw(TextView textView, DrawingContext dc)
    {
        if (OpenOffset < 0) return;
        var builder = new BackgroundGeometryBuilder { CornerRadius = 2, AlignToWholePixels = true };
        builder.AddSegment(textView, new TextSegment { StartOffset = OpenOffset, Length = 1 });
        builder.CloseFigure();
        builder.AddSegment(textView, new TextSegment { StartOffset = CloseOffset, Length = 1 });
        var geo = builder.CreateGeometry();
        if (geo != null) dc.DrawGeometry(Background, null, geo);
    }
}

/// <summary>调试当前行、错误行高亮。</summary>
public sealed class LineMarkRenderer : IBackgroundRenderer
{
    readonly EditorTab _tab;
    public LineMarkRenderer(EditorTab tab) => _tab = tab;
    public KnownLayer Layer => KnownLayer.Background;
    public Brush DebugBrush { get; set; } = new SolidColorBrush(Color.FromArgb(0x60, 0xE8, 0xC1, 0x5A));
    public Brush ErrorBrush { get; set; } = new SolidColorBrush(Color.FromArgb(0x30, 0xF2, 0x4D, 0x4D));
    public Brush WarningBrush { get; set; } = new SolidColorBrush(Color.FromArgb(0x22, 0xE8, 0xC1, 0x5A));

    public void Draw(TextView textView, DrawingContext dc)
    {
        if (!textView.VisualLinesValid) return;
        foreach (var vl in textView.VisualLines)
        {
            int ln = vl.FirstDocumentLine.LineNumber;
            Brush? b = null;
            if (ln == _tab.DebugLine) b = DebugBrush;
            else if (_tab.ErrorLines.TryGetValue(ln, out var isErr)) b = isErr ? ErrorBrush : WarningBrush;
            if (b == null) continue;
            double y = vl.VisualTop - textView.ScrollOffset.Y;
            dc.DrawRectangle(b, null, new Rect(0, y, textView.ActualWidth + textView.ScrollOffset.X + 2000, vl.Height));
        }
    }
}

/// <summary>断点栏：单击切换断点，右键设置条件/书签；显示条件断点、书签和调试箭头。</summary>
public sealed class BreakpointMargin : AbstractMargin
{
    readonly EditorTab _tab;
    public Brush BreakBrush { get; set; } = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D));
    public Brush ArrowBrush { get; set; } = new SolidColorBrush(Color.FromRgb(0xF5, 0xC5, 0x42));
    public Brush BookmarkBrush { get; set; } = new SolidColorBrush(Color.FromRgb(0x4D, 0x9C, 0xF2));
    static readonly Typeface Face = new("Segoe UI");

    public BreakpointMargin(EditorTab tab)
    {
        _tab = tab;
        Cursor = Cursors.Hand;
        ToolTip = "单击：设置/取消断点 (F4)\n右键：断点条件、书签";
    }

    protected override Size MeasureOverride(Size availableSize) => new(28, 0);

    protected override void OnTextViewChanged(TextView oldTextView, TextView newTextView)
    {
        if (oldTextView != null) oldTextView.VisualLinesChanged -= OnLines;
        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView != null) newTextView.VisualLinesChanged += OnLines;
        InvalidateVisual();
    }

    void OnLines(object? sender, EventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var tv = TextView;
        if (tv == null || !tv.VisualLinesValid) return;
        var bps = _tab.BreakpointInfos().GroupBy(b => b.Line).ToDictionary(g => g.Key, g => g.First().Condition);
        var marks = _tab.BookmarkLines();
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var vl in tv.VisualLines)
        {
            int ln = vl.FirstDocumentLine.LineNumber;
            double y = vl.VisualTop - tv.ScrollOffset.Y;
            double cy = y + vl.Height / 2;
            if (marks.Contains(ln))
            {
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    c.BeginFigure(new Point(21, cy - 6), true, true);
                    c.LineTo(new Point(27, cy - 6), true, false);
                    c.LineTo(new Point(27, cy + 6), true, false);
                    c.LineTo(new Point(24, cy + 3), true, false);
                    c.LineTo(new Point(21, cy + 6), true, false);
                }
                g.Freeze();
                dc.DrawGeometry(BookmarkBrush, null, g);
            }
            if (bps.TryGetValue(ln, out var cond))
            {
                dc.DrawEllipse(BreakBrush, null, new Point(10, cy), 5.5, 5.5);
                if (!string.IsNullOrWhiteSpace(cond))
                {
                    var ft = new FormattedText("?", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 9, Brushes.White, dpi) { };
                    ft.SetFontWeight(FontWeights.Bold);
                    dc.DrawText(ft, new Point(10 - ft.Width / 2, cy - ft.Height / 2));
                }
            }
            if (ln == _tab.DebugLine)
            {
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    c.BeginFigure(new Point(3, cy - 5), true, true);
                    c.LineTo(new Point(11, cy - 5), true, false);
                    c.LineTo(new Point(17, cy), true, false);
                    c.LineTo(new Point(11, cy + 5), true, false);
                    c.LineTo(new Point(3, cy + 5), true, false);
                }
                g.Freeze();
                dc.DrawGeometry(ArrowBrush, null, g);
            }
        }
    }

    protected override HitTestResult HitTestCore(PointHitTestParameters p) => new PointHitTestResult(this, p.HitPoint);

    int LineAt(MouseEventArgs e)
    {
        var tv = TextView;
        if (tv == null) return 0;
        var pos = e.GetPosition(tv);
        var vl = tv.GetVisualLineFromVisualTop(pos.Y + tv.ScrollOffset.Y);
        return vl?.FirstDocumentLine.LineNumber ?? 0;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        int ln = LineAt(e);
        if (ln > 0) _tab.ToggleBreakpoint(ln);
        e.Handled = true;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        int ln = LineAt(e);
        if (ln <= 0) return;
        var menu = new System.Windows.Controls.ContextMenu();
        System.Windows.Controls.MenuItem Item(string header, string cmd)
        {
            var mi = new System.Windows.Controls.MenuItem { Header = header };
            mi.Click += (_, _) => _tab.RequestCommand(cmd, ln);
            return mi;
        }
        bool has = _tab.BreakpointInfos().Any(b => b.Line == ln);
        menu.Items.Add(Item(has ? "取消断点" : "设置断点", "breakpoint"));
        menu.Items.Add(Item("断点条件…", "bpcondition"));
        menu.Items.Add(new System.Windows.Controls.Separator());
        menu.Items.Add(Item(_tab.BookmarkLines().Contains(ln) ? "取消书签" : "设置书签", "bookmark"));
        menu.PlacementTarget = this;
        menu.IsOpen = true;
        e.Handled = true;
    }
}

/// <summary>代码补全项；片段中的 $0 表示补全后光标位置。</summary>
public sealed class CompletionItem : ICompletionData
{
    readonly string _insert;
    readonly string _description;
    public CompletionItem(string text, string kind, string? insert = null, string? description = null, string glyph = "", string brushKey = "Fg.Dim", double priority = 0)
    {
        Text = text;
        Kind = kind;
        _insert = insert ?? text;
        _description = description ?? kind;
        Glyph = glyph;
        BrushKey = brushKey;
        Priority = priority;
    }
    public string Kind { get; }
    public string Glyph { get; }
    public string BrushKey { get; }
    public ImageSource? Image => null;
    public string Text { get; }
    public object Content
    {
        get
        {
            var panel = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            var g = new System.Windows.Controls.TextBlock
            {
                Text = Glyph.Length > 0 ? Glyph : "\uE8A5",
                FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
                FontSize = 12,
                Width = 20,
                VerticalAlignment = VerticalAlignment.Center,
            };
            g.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, BrushKey);
            panel.Children.Add(g);
            panel.Children.Add(new System.Windows.Controls.TextBlock { Text = Text, VerticalAlignment = VerticalAlignment.Center });
            var k = new System.Windows.Controls.TextBlock { Text = "  " + Kind, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.6 };
            panel.Children.Add(k);
            return panel;
        }
    }
    public object Description => Kind == "片段" ? "代码模板：\n" + _insert.Replace("$0", "") : _description;
    public double Priority { get; }

    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
    {
        var text = _insert;
        if (text.Contains('\n'))
        {
            var line = textArea.Document.GetLineByOffset(completionSegment.Offset);
            var indent = CppIndentationStrategy.LeadingWhitespace(textArea.Document.GetText(line));
            text = text.Replace("\r\n", "\n").Replace("\n", "\n" + indent);
        }
        int caret = text.IndexOf("$0", StringComparison.Ordinal);
        text = text.Replace("$0", "");
        int start = completionSegment.Offset;
        textArea.Document.Replace(completionSegment, text);
        if (caret >= 0) textArea.Caret.Offset = start + caret;
    }
}

/// <summary>函数参数提示（OverloadInsightWindow 的数据源），当前参数加粗。</summary>
public sealed class SignatureProvider : IOverloadProvider
{
    List<string> _sigs = new();
    int _arg;
    int _selected;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public void Update(List<string> sigs, int arg)
    {
        bool same = sigs.SequenceEqual(_sigs);
        _sigs = sigs;
        _arg = arg;
        if (!same) _selected = BestIndex();
        if (_selected >= _sigs.Count) _selected = 0;
        Raise(nameof(Count)); Raise(nameof(SelectedIndex)); Raise(nameof(CurrentIndexText)); Raise(nameof(CurrentHeader)); Raise(nameof(CurrentContent));
    }

    int BestIndex()
    {
        for (int i = 0; i < _sigs.Count; i++) if (SplitParams(_sigs[i], out _, out _).Count > _arg) return i;
        return 0;
    }

    void Raise(string n) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(n));

    public int SelectedIndex
    {
        get => _selected;
        set { _selected = Math.Clamp(value, 0, Math.Max(0, _sigs.Count - 1)); Raise(nameof(SelectedIndex)); Raise(nameof(CurrentIndexText)); Raise(nameof(CurrentHeader)); Raise(nameof(CurrentContent)); }
    }
    public int Count => _sigs.Count;
    public string? CurrentIndexText => _sigs.Count > 1 ? $"{_selected + 1}/{_sigs.Count}" : null;

    public object CurrentHeader
    {
        get
        {
            var tb = new System.Windows.Controls.TextBlock { FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI") };
            if (_sigs.Count == 0) return tb;
            var sig = _sigs[_selected];
            var ps = SplitParams(sig, out var head, out var tail);
            tb.Inlines.Add(new System.Windows.Documents.Run(head + "("));
            for (int i = 0; i < ps.Count; i++)
            {
                var run = new System.Windows.Documents.Run(ps[i].Trim());
                if (i == _arg) { run.FontWeight = FontWeights.Bold; run.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Accent"); }
                tb.Inlines.Add(run);
                if (i < ps.Count - 1) tb.Inlines.Add(new System.Windows.Documents.Run(", "));
            }
            tb.Inlines.Add(new System.Windows.Documents.Run(")" + tail));
            return tb;
        }
    }

    public object? CurrentContent => _sigs.Count > 1 ? "↑/↓ 切换重载" : null;

    /// <summary>拆分签名中顶层括号内的参数。</summary>
    public static List<string> SplitParams(string sig, out string head, out string tail)
    {
        int open = -1, depth = 0, close = -1;
        for (int i = 0; i < sig.Length; i++)
        {
            char c = sig[i];
            if (c == '(') { if (depth == 0 && open < 0) open = i; depth++; }
            else if (c == ')') { depth--; if (depth == 0 && open >= 0) { close = i; break; } }
        }
        if (open < 0 || close < 0) { head = sig; tail = ""; return new List<string>(); }
        head = sig[..open];
        tail = sig[(close + 1)..];
        var inner = sig[(open + 1)..close];
        var list = new List<string>();
        int d = 0, start = 0;
        for (int i = 0; i < inner.Length; i++)
        {
            char c = inner[i];
            if (c is '(' or '<' or '[' or '{') d++;
            else if (c is ')' or '>' or ']' or '}') d--;
            else if (c == ',' && d == 0) { list.Add(inner[start..i]); start = i + 1; }
        }
        if (inner.Trim().Length > 0) list.Add(inner[start..]);
        return list;
    }
}

public static class CppWords
{
    public static readonly string[] Keywords = (
        "alignas alignof auto bool break case catch char class const constexpr const_cast continue decltype default delete do double " +
        "dynamic_cast else enum explicit extern false float for friend goto if inline int long mutable namespace new noexcept nullptr " +
        "operator private protected public register reinterpret_cast return short signed sizeof static static_assert static_cast struct " +
        "switch template this throw true try typedef typeid typename union unsigned using virtual void volatile while " +
        "include define ifdef ifndef endif pragma").Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
}
