using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using CppForge.CodeModel;

namespace CppForge;

/// <summary>结构面板（类浏览器）节点。</summary>
public sealed class SymbolNode : INotifyPropertyChanged
{
    public string Name { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Tip { get; init; } = "";
    public string Glyph { get; init; } = "";
    public string BrushKey { get; init; } = "Fg.Dim";
    public string File { get; init; } = "";
    public int Line { get; init; }
    public ObservableCollection<SymbolNode> Children { get; } = new();
    bool _expanded = true;
    public bool IsExpanded
    {
        get => _expanded;
        set { _expanded = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    public Brush GlyphBrush => Application.Current.TryFindResource(BrushKey) as Brush ?? Brushes.Gray;

    public static SymbolNode FromSymbol(Symbol s)
    {
        var (glyph, brush) = s.Kind switch
        {
            SymKind.Namespace => ("\uE8B7", "Fg.Dim"),
            SymKind.Class or SymKind.Struct or SymKind.Union => ("\uE8FD", "Msg.Warning"),
            SymKind.Enum => ("\uE8FD", "Msg.Ok"),
            SymKind.EnumValue => ("\uE8EC", "Msg.Ok"),
            SymKind.Function or SymKind.Method or SymKind.Constructor or SymKind.Destructor => ("\uE8F1", "Accent"),
            SymKind.Field or SymKind.Variable => ("\uE8EC", "Msg.Note"),
            SymKind.Typedef => ("\uE8FD", "Fg.Dim"),
            SymKind.Macro => ("\uE943", "Msg.Error"),
            _ => ("\uE8A5", "Fg.Dim"),
        };
        string detail = s.Kind switch
        {
            SymKind.Function or SymKind.Method => s.Args + (s.Type.Length > 0 ? " : " + s.Type : ""),
            SymKind.Constructor or SymKind.Destructor => s.Args,
            SymKind.Field or SymKind.Variable => ": " + s.Type,
            SymKind.Typedef => "= " + s.Type,
            SymKind.Macro => s.Args,
            _ => "",
        };
        var name = s.Qualifier.Length > 0 && s.Parent == null ? s.Qualifier + "::" + s.Name : s.Name;
        return new SymbolNode
        {
            Name = name,
            Detail = detail.Length > 60 ? detail[..60] + "…" : detail,
            Tip = $"{s.Signature}\n{s.KindText} · {Path.GetFileName(s.File)}:{s.Line}",
            Glyph = glyph,
            BrushKey = brush,
            File = s.File,
            Line = s.Line,
        };
    }
}

public sealed class BookmarkEntry
{
    public string File { get; init; } = "";
    public int Line { get; init; }
    public string Preview { get; init; } = "";
    public string Location => $"{Path.GetFileName(File)}:{Line}";
}

public sealed class BreakpointEntry
{
    public string File { get; init; } = "";
    public int Line { get; init; }
    public string Condition { get; init; } = "";
    public string Location => $"{Path.GetFileName(File)}:{Line}";
    public string ConditionText => string.IsNullOrWhiteSpace(Condition) ? "" : "条件: " + Condition;
}

public sealed class WatchEntry : INotifyPropertyChanged
{
    public string Name { get; init; } = "";
    string _value = "";
    public string Value
    {
        get => _value;
        set { _value = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}
