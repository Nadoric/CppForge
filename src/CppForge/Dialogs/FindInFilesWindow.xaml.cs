using System.Windows;

namespace CppForge.Dialogs;

public partial class FindInFilesWindow : Window
{
    static bool _case, _word, _regex;
    static int _scope = 2;
    static string _masks = "*.c;*.cpp;*.cc;*.cxx;*.h;*.hpp;*.txt";

    public FindInFilesWindow(string initial, bool hasWorkspace)
    {
        InitializeComponent();
        PatternBox.Text = initial;
        CaseBox.IsChecked = _case;
        WordBox.IsChecked = _word;
        RegexBox.IsChecked = _regex;
        MaskBox.Text = _masks;
        ScopeBox.ItemsSource = new[] { "当前文件", "所有打开的文件", hasWorkspace ? "整个项目 / 文件夹" : "整个项目 / 文件夹（未打开）" };
        ScopeBox.SelectedIndex = hasWorkspace ? _scope : Math.Min(_scope, 1);
        Loaded += (_, _) => { PatternBox.Focus(); PatternBox.SelectAll(); };
    }

    public string Pattern => PatternBox.Text;
    public bool MatchCase => CaseBox.IsChecked == true;
    public bool WholeWord => WordBox.IsChecked == true;
    public bool UseRegex => RegexBox.IsChecked == true;
    public int Scope => ScopeBox.SelectedIndex;
    public string Masks => MaskBox.Text;

    void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(PatternBox.Text)) return;
        _case = MatchCase; _word = WholeWord; _regex = UseRegex; _scope = Scope; _masks = Masks;
        DialogResult = true;
    }
}
