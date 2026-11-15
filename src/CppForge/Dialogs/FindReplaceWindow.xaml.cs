using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using ICSharpCode.AvalonEdit;

namespace CppForge.Dialogs;

public partial class FindReplaceWindow : Window
{
    readonly Func<TextEditor?> _editor;
    public bool AllowClose { get; set; }

    public FindReplaceWindow(Func<TextEditor?> editor)
    {
        InitializeComponent();
        _editor = editor;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Hide(); };
        Closing += (_, e) => { if (!AllowClose) { e.Cancel = true; Hide(); } };
    }

    public void ShowFor(string? selected, bool replace)
    {
        if (!string.IsNullOrEmpty(selected) && !selected.Contains('\n')) FindBox.Text = selected;
        Title = replace ? "替换" : "查找";
        StatusText.Text = "";
        Show();
        Activate();
        (replace && FindBox.Text.Length > 0 ? ReplaceBox : FindBox).Focus();
        FindBox.SelectAll();
    }

    Regex? BuildRegex()
    {
        if (string.IsNullOrEmpty(FindBox.Text)) return null;
        var pattern = UseRegex.IsChecked == true ? FindBox.Text : Regex.Escape(FindBox.Text);
        if (WholeWord.IsChecked == true) pattern = $@"\b{pattern}\b";
        var opts = RegexOptions.Multiline;
        if (MatchCase.IsChecked != true) opts |= RegexOptions.IgnoreCase;
        try { return new Regex(pattern, opts); }
        catch (ArgumentException ex) { StatusText.Text = "正则表达式错误：" + ex.Message; return null; }
    }

    public bool FindNext(bool forward = true)
    {
        var ed = _editor();
        var re = BuildRegex();
        if (ed == null || re == null) return false;
        var text = ed.Document.Text;
        Match? m;
        if (forward)
        {
            int start = ed.SelectionStart + ed.SelectionLength;
            m = re.Match(text, Math.Min(start, text.Length));
            if (!m.Success) { m = re.Match(text, 0); if (m.Success) StatusText.Text = "已从文件开头继续查找"; }
        }
        else
        {
            int start = ed.SelectionStart;
            m = re.Matches(text).LastOrDefault(x => x.Index < start) ?? re.Matches(text).LastOrDefault();
        }
        if (m == null || !m.Success || m.Length == 0 && !m.Success)
        {
            StatusText.Text = $"找不到 “{FindBox.Text}”";
            return false;
        }
        ed.Select(m.Index, m.Length);
        var loc = ed.Document.GetLocation(m.Index);
        ed.ScrollTo(loc.Line, loc.Column);
        if (!forward || StatusText.Text.StartsWith("找不到")) StatusText.Text = "";
        return true;
    }

    void FindNext_Click(object sender, RoutedEventArgs e) => FindNext(true);
    void FindPrev_Click(object sender, RoutedEventArgs e) => FindNext(false);

    void Replace_Click(object sender, RoutedEventArgs e)
    {
        var ed = _editor();
        var re = BuildRegex();
        if (ed == null || re == null) return;
        if (ed.SelectionLength > 0)
        {
            var m = re.Match(ed.SelectedText);
            if (m.Success && m.Index == 0 && m.Length == ed.SelectionLength)
            {
                var rep = UseRegex.IsChecked == true ? m.Result(ReplaceBox.Text) : ReplaceBox.Text;
                ed.Document.Replace(ed.SelectionStart, ed.SelectionLength, rep);
            }
        }
        FindNext(true);
    }

    void ReplaceAll_Click(object sender, RoutedEventArgs e)
    {
        var ed = _editor();
        var re = BuildRegex();
        if (ed == null || re == null) return;
        var matches = re.Matches(ed.Document.Text).Cast<Match>().Where(m => m.Length > 0).ToList();
        ed.Document.BeginUpdate();
        for (int i = matches.Count - 1; i >= 0; i--)
        {
            var m = matches[i];
            var rep = UseRegex.IsChecked == true ? m.Result(ReplaceBox.Text) : ReplaceBox.Text;
            ed.Document.Replace(m.Index, m.Length, rep);
        }
        ed.Document.EndUpdate();
        StatusText.Text = $"已替换 {matches.Count} 处";
    }
}
