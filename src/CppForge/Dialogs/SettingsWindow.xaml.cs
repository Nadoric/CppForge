using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CppForge.Models;
using CppForge.Services;
using Microsoft.Win32;

namespace CppForge.Dialogs;

public partial class SettingsWindow : Window
{
    public AppSettings Result { get; }
    CompilerSet? _editing;
    CodeSnippet? _snip;
    bool _loading;

    static readonly string[] CppStds = { "c++98", "c++11", "c++14", "c++17", "c++20", "c++23", "gnu++11", "gnu++14", "gnu++17", "gnu++20", "gnu++23" };
    static readonly string[] CStds = { "c89", "c99", "c11", "c17", "c2x", "gnu99", "gnu11", "gnu17" };

    public SettingsWindow(AppSettings current, string? page = null)
    {
        InitializeComponent();
        Result = current.Clone();
        CppStd.ItemsSource = CppStds;
        CStd.ItemsSource = CStds;
        OptLevel.ItemsSource = new[] { "-O0", "-O1", "-O2", "-O3", "-Os", "-Og" };
        FontSizeBox.ItemsSource = new[] { 10, 11, 12, 13, 14, 15, 16, 17, 18, 20, 22, 24, 28 };
        TabSizeBox.ItemsSource = new[] { 2, 4, 8 };
        ThemeBox.ItemsSource = new[] { "深色", "浅色" };
        FormatStyleBox.ItemsSource = new[] { "java", "kr", "allman", "stroustrup", "whitesmith", "google", "linux", "gnu", "otbs" };

        // 编译器配置
        RefreshSetList(Result.CurrentSet);
        SaveBefore.IsChecked = Result.SaveBeforeCompile;
        CompilerDir.TextChanged += (_, _) => UpdateCompilerInfo();

        // 编辑器
        FontFamilyBox.Text = Result.FontFamily;
        FontSizeBox.SelectedItem = (int)Math.Round(Result.FontSize);
        if (FontSizeBox.SelectedItem == null) FontSizeBox.SelectedItem = 16;
        TabSizeBox.SelectedItem = Result.TabSize;
        if (TabSizeBox.SelectedItem == null) TabSizeBox.SelectedItem = 4;
        UseSpaces.IsChecked = Result.UseSpaces;
        WordWrap.IsChecked = Result.WordWrap;
        ShowWs.IsChecked = Result.ShowWhitespace;
        FontFamilyBox.TextChanged += (_, _) => UpdatePreview();
        FontSizeBox.SelectionChanged += (_, _) => UpdatePreview();
        UpdatePreview();

        // 补全
        AutoComplete.IsChecked = Result.AutoComplete;
        MemberCompletion.IsChecked = Result.MemberCompletion;
        ParamTips.IsChecked = Result.ParameterTips;
        HoverInfo.IsChecked = Result.HoverInfo;
        CtrlClick.IsChecked = Result.CtrlClickNavigate;

        // 模板
        RefreshSnipList(0);
        NewFileTpl.Text = Result.NewFileTemplate.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);

        // 格式化
        FormatStyleBox.SelectedItem = Result.FormatStyle;
        if (FormatStyleBox.SelectedItem == null) FormatStyleBox.SelectedIndex = 0;
        PadOper.IsChecked = Result.FormatPadOperators;

        // 调试
        HoverEval.IsChecked = Result.DebugHoverEval;
        CpuOnSignal.IsChecked = Result.DebugShowCpuOnSignal;

        // 外观 / 工具
        ThemeBox.SelectedIndex = Result.Theme == "Light" ? 1 : 0;
        CMakePathBox.Text = Result.CMakePath;
        AStylePathBox.Text = Result.AStylePath;
        UpdateToolInfo();
        CMakePathBox.TextChanged += (_, _) => UpdateToolInfo();
        AStylePathBox.TextChanged += (_, _) => UpdateToolInfo();

        var idx = Nav.Items.Cast<ListBoxItem>().ToList().FindIndex(i => (string)i.Tag == page);
        Nav.SelectedIndex = idx < 0 ? 0 : idx;
    }

    void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var tag = (Nav.SelectedItem as ListBoxItem)?.Tag as string ?? "compiler";
        var pages = new Dictionary<string, FrameworkElement>
        {
            ["compiler"] = PageCompiler, ["editor"] = PageEditor, ["completion"] = PageCompletion, ["snippets"] = PageSnippets,
            ["format"] = PageFormat, ["debug"] = PageDebug, ["appearance"] = PageAppearance, ["tools"] = PageTools,
        };
        foreach (var (k, v) in pages) v.Visibility = k == tag ? Visibility.Visible : Visibility.Collapsed;
        if (tag is "format" or "tools") UpdateToolInfo();
    }

    // ---------- 编译器配置 ----------

    void RefreshSetList(int select)
    {
        _loading = true;
        SetList.ItemsSource = null;
        SetList.ItemsSource = Result.CompilerSets.Select(s => s.Name).ToList();
        _loading = false;
        SetList.SelectedIndex = Math.Clamp(select, 0, Result.CompilerSets.Count - 1);
    }

    void StoreSet()
    {
        if (_editing == null) return;
        _editing.Name = string.IsNullOrWhiteSpace(SetName.Text) ? _editing.Name : SetName.Text.Trim();
        _editing.BinDir = CompilerDir.Text.Trim();
        _editing.CppStandard = CppStd.SelectedItem as string ?? "c++17";
        _editing.CStandard = CStd.SelectedItem as string ?? "c11";
        _editing.OptimizeLevel = OptLevel.SelectedItem as string ?? "-O2";
        _editing.ExtraCompileFlags = ExtraCompile.Text.Trim();
        _editing.ExtraLinkFlags = ExtraLink.Text.Trim();
        _editing.IncludeDirs = IncludeDirs.Text.Trim();
        _editing.LibDirs = LibDirs.Text.Trim();
        _editing.EnableWarnings = Warnings.IsChecked == true;
        _editing.StaticLink = StaticLink.IsChecked == true;
        _editing.DebugInfo = DebugInfo.IsChecked == true;
    }

    void SetList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        StoreSet();
        int i = SetList.SelectedIndex;
        if (i < 0 || i >= Result.CompilerSets.Count) { _editing = null; return; }
        _editing = Result.CompilerSets[i];
        _loading = true;
        SetName.Text = _editing.Name;
        CompilerDir.Text = _editing.BinDir;
        CppStd.SelectedItem = _editing.CppStandard;
        CStd.SelectedItem = _editing.CStandard;
        OptLevel.SelectedItem = _editing.OptimizeLevel;
        ExtraCompile.Text = _editing.ExtraCompileFlags;
        ExtraLink.Text = _editing.ExtraLinkFlags;
        IncludeDirs.Text = _editing.IncludeDirs;
        LibDirs.Text = _editing.LibDirs;
        Warnings.IsChecked = _editing.EnableWarnings;
        StaticLink.IsChecked = _editing.StaticLink;
        DebugInfo.IsChecked = _editing.DebugInfo;
        _loading = false;
        UpdateCompilerInfo();
    }

    void SetName_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _editing == null || string.IsNullOrWhiteSpace(SetName.Text)) return;
        _editing.Name = SetName.Text.Trim();
        int i = SetList.SelectedIndex;
        _loading = true;
        SetList.ItemsSource = Result.CompilerSets.Select(s => s.Name).ToList();
        SetList.SelectedIndex = i;
        _loading = false;
    }

    string UniqueName(string baseName)
    {
        var name = baseName;
        int n = 2;
        while (Result.CompilerSets.Any(s => s.Name == name)) name = $"{baseName} {n++}";
        return name;
    }

    void SetAdd_Click(object sender, RoutedEventArgs e)
    {
        StoreSet();
        Result.CompilerSets.Add(new CompilerSet { Name = UniqueName("新编译器配置") });
        _editing = null;
        RefreshSetList(Result.CompilerSets.Count - 1);
    }

    void SetCopy_Click(object sender, RoutedEventArgs e)
    {
        StoreSet();
        if (_editing == null) return;
        var c = _editing.Clone();
        c.Name = UniqueName(_editing.Name + " 副本");
        Result.CompilerSets.Add(c);
        _editing = null;
        RefreshSetList(Result.CompilerSets.Count - 1);
    }

    void SetDelete_Click(object sender, RoutedEventArgs e)
    {
        if (Result.CompilerSets.Count <= 1 || _editing == null) { MessageBox.Show(this, "至少要保留一个编译器配置。", "编译器配置", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        int i = SetList.SelectedIndex;
        Result.CompilerSets.Remove(_editing);
        _editing = null;
        if (Result.CurrentSet >= Result.CompilerSets.Count) Result.CurrentSet = Result.CompilerSets.Count - 1;
        RefreshSetList(Math.Max(0, i - 1));
    }

    void UpdateCompilerInfo()
    {
        var dir = string.IsNullOrWhiteSpace(CompilerDir.Text) ? CompilerService.Detect() : CompilerDir.Text.Trim();
        var gpp = string.IsNullOrEmpty(dir) ? "" : Path.Combine(dir, "g++.exe");
        if (gpp == "" || !File.Exists(gpp))
        {
            CompilerInfo.Text = "未找到 g++.exe。请安装 MinGW-w64 或指定其 bin 目录。";
            return;
        }
        var gdb = File.Exists(Path.Combine(dir, "gdb.exe")) ? "，已找到 gdb" : "，未找到 gdb（无法调试）";
        var make = File.Exists(Path.Combine(dir, "mingw32-make.exe")) ? "，已找到 mingw32-make" : "";
        CompilerInfo.Text = (string.IsNullOrWhiteSpace(CompilerDir.Text) ? "自动检测到：" : "使用：") + gpp + gdb + make + "  " + GetVersion(gpp);
    }

    static string GetVersion(string gpp)
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo(gpp, "-dumpfullversion -dumpversion")
            {
                RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            });
            if (p == null) return "";
            var v = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(3000);
            return v.Length > 0 ? $"(GCC {v})" : "";
        }
        catch { return ""; }
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "选择包含 g++.exe 的 bin 目录" };
        if (dlg.ShowDialog(this) == true) CompilerDir.Text = dlg.FolderName;
    }

    void Detect_Click(object sender, RoutedEventArgs e)
    {
        var d = CompilerService.Detect();
        if (d == "") MessageBox.Show(this, "没有检测到 MinGW 编译器。", "自动检测", MessageBoxButton.OK, MessageBoxImage.Information);
        CompilerDir.Text = d;
    }

    // ---------- 编辑器 ----------

    void UpdatePreview()
    {
        try { FontPreview.FontFamily = new FontFamily(FontFamilyBox.Text); } catch { }
        if (FontSizeBox.SelectedItem is int sz) FontPreview.FontSize = sz;
    }

    // ---------- 代码模板 ----------

    void RefreshSnipList(int select)
    {
        _loading = true;
        SnipList.ItemsSource = null;
        SnipList.ItemsSource = Result.Snippets.Select(s => s.Name).ToList();
        _loading = false;
        _snip = null;
        if (Result.Snippets.Count > 0) SnipList.SelectedIndex = Math.Clamp(select, 0, Result.Snippets.Count - 1);
        else { SnipName.Text = SnipDesc.Text = SnipBody.Text = ""; }
    }

    void SnipList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        int i = SnipList.SelectedIndex;
        _snip = i >= 0 && i < Result.Snippets.Count ? Result.Snippets[i] : null;
        _loading = true;
        SnipName.Text = _snip?.Name ?? "";
        SnipDesc.Text = _snip?.Description ?? "";
        SnipBody.Text = (_snip?.Body ?? "").Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
        _loading = false;
    }

    void SnipField_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading || _snip == null) return;
        _snip.Description = SnipDesc.Text;
        _snip.Body = SnipBody.Text.Replace("\r\n", "\n");
        if (sender == SnipName && !string.IsNullOrWhiteSpace(SnipName.Text))
        {
            _snip.Name = SnipName.Text.Trim();
            int i = SnipList.SelectedIndex;
            _loading = true;
            SnipList.ItemsSource = Result.Snippets.Select(s => s.Name).ToList();
            SnipList.SelectedIndex = i;
            _loading = false;
        }
    }

    void SnipAdd_Click(object sender, RoutedEventArgs e)
    {
        Result.Snippets.Add(new CodeSnippet { Name = "snippet" + (Result.Snippets.Count + 1), Description = "新模板", Body = "$0" });
        RefreshSnipList(Result.Snippets.Count - 1);
        SnipName.Focus();
        SnipName.SelectAll();
    }

    void SnipDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_snip == null) return;
        int i = SnipList.SelectedIndex;
        Result.Snippets.Remove(_snip);
        RefreshSnipList(Math.Max(0, i - 1));
    }

    void SnipReset_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "恢复默认代码模板？自定义的模板会被删除。", "代码模板", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Result.Snippets = AppSettings.DefaultSnippets();
        NewFileTpl.Text = AppSettings.DefaultNewFileTemplate.Replace("\n", Environment.NewLine);
        RefreshSnipList(0);
    }

    // ---------- 工具 ----------

    void UpdateToolInfo()
    {
        var tmp = Result.Clone();
        tmp.CMakePath = CMakePathBox.Text.Trim();
        tmp.AStylePath = AStylePathBox.Text.Trim();
        var cmake = CompilerService.FindCMake(tmp);
        var (fmt, isA) = CompilerService.FindFormatter(tmp, _editing ?? tmp.Set);
        ToolsInfo.Text = $"CMake：{cmake ?? "未找到（项目构建方式选 CMake 时需要）"}\n格式化：{(fmt != null ? fmt : "未找到 astyle / clang-format，将使用内置格式化器")}";
        FormatterInfo.Text = fmt != null
            ? $"检测到外部格式化工具：{fmt}（{(isA ? "astyle，使用下面的风格" : "clang-format，LLVM 风格")}）。工具运行失败时自动改用内置格式化器。"
            : "没有检测到 astyle 或 clang-format，格式化（Ctrl+Shift+A）将使用内置格式化器。可在「外部工具」页指定 astyle.exe 路径。";
    }

    void BrowseCMake_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "选择 cmake.exe", Filter = "cmake.exe|cmake.exe|可执行文件|*.exe" };
        if (dlg.ShowDialog(this) == true) CMakePathBox.Text = dlg.FileName;
    }

    void BrowseAStyle_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "选择 astyle.exe 或 clang-format.exe", Filter = "可执行文件|*.exe" };
        if (dlg.ShowDialog(this) == true) AStylePathBox.Text = dlg.FileName;
    }

    void Ok_Click(object sender, RoutedEventArgs e)
    {
        StoreSet();
        var dup = Result.CompilerSets.GroupBy(s => s.Name).FirstOrDefault(g => g.Count() > 1);
        if (dup != null) { MessageBox.Show(this, $"编译器配置名称重复：{dup.Key}", "选项", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        Result.SaveBeforeCompile = SaveBefore.IsChecked == true;
        Result.FontFamily = string.IsNullOrWhiteSpace(FontFamilyBox.Text) ? "Consolas" : FontFamilyBox.Text.Trim();
        Result.FontSize = FontSizeBox.SelectedItem is int fs ? fs : 16;
        Result.TabSize = TabSizeBox.SelectedItem is int ts ? ts : 4;
        Result.UseSpaces = UseSpaces.IsChecked == true;
        Result.WordWrap = WordWrap.IsChecked == true;
        Result.ShowWhitespace = ShowWs.IsChecked == true;
        Result.AutoComplete = AutoComplete.IsChecked == true;
        Result.MemberCompletion = MemberCompletion.IsChecked == true;
        Result.ParameterTips = ParamTips.IsChecked == true;
        Result.HoverInfo = HoverInfo.IsChecked == true;
        Result.CtrlClickNavigate = CtrlClick.IsChecked == true;
        Result.NewFileTemplate = NewFileTpl.Text.Replace("\r\n", "\n");
        Result.Snippets.RemoveAll(s => string.IsNullOrWhiteSpace(s.Name));
        Result.FormatStyle = FormatStyleBox.SelectedItem as string ?? "java";
        Result.FormatPadOperators = PadOper.IsChecked == true;
        Result.DebugHoverEval = HoverEval.IsChecked == true;
        Result.DebugShowCpuOnSignal = CpuOnSignal.IsChecked == true;
        Result.Theme = ThemeBox.SelectedIndex == 1 ? "Light" : "Dark";
        Result.CMakePath = CMakePathBox.Text.Trim();
        Result.AStylePath = AStylePathBox.Text.Trim();
        DialogResult = true;
    }
}
