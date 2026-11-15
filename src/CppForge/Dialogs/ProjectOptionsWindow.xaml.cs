using System.Windows;
using System.Windows.Controls;
using CppForge.Models;

namespace CppForge.Dialogs;

public partial class ProjectOptionsWindow : Window
{
    readonly CppProject _p;
    readonly Dictionary<string, SourceFileOptions> _files = new(StringComparer.OrdinalIgnoreCase);
    bool _loading;
    const string Follow = "（跟随编译器配置）";

    public ProjectOptionsWindow(CppProject project, AppSettings settings, string? selectFile = null)
    {
        InitializeComponent();
        _p = project;
        Title = $"项目选项 - {project.Name}";
        NameBox.Text = project.Name;
        OutputBox.Text = project.OutputName;
        ArgsBox.Text = project.RunArguments;
        WorkDirBox.Text = project.WorkingDirectory;
        BuildBox.ItemsSource = new[] { "内置增量编译（推荐）", "Makefile（mingw32-make）", "CMake（MinGW Makefiles）" };
        BuildBox.SelectedIndex = (int)project.BuildSystem;

        SetBox.ItemsSource = new[] { "（跟随工具栏当前配置）" }.Concat(settings.CompilerSets.Select(s => s.Name)).ToList();
        SetBox.SelectedIndex = Math.Max(0, settings.CompilerSets.FindIndex(s => s.Name == AppSettings.MigrateSetName(project.CompilerSet)) + 1);
        CppStdBox.ItemsSource = new[] { Follow, "c++98", "c++11", "c++14", "c++17", "c++20", "c++23", "gnu++11", "gnu++14", "gnu++17", "gnu++20", "gnu++23" };
        CStdBox.ItemsSource = new[] { Follow, "c89", "c99", "c11", "c17", "c2x", "gnu99", "gnu11", "gnu17" };
        OptBox.ItemsSource = new[] { Follow, "-O0", "-O1", "-O2", "-O3", "-Os", "-Og" };
        StaticBox.ItemsSource = new[] { Follow, "是", "否" };
        CppStdBox.SelectedItem = string.IsNullOrEmpty(project.CppStandard) ? Follow : project.CppStandard;
        CStdBox.SelectedItem = string.IsNullOrEmpty(project.CStandard) ? Follow : project.CStandard;
        OptBox.SelectedItem = string.IsNullOrEmpty(project.OptimizeLevel) ? Follow : project.OptimizeLevel;
        StaticBox.SelectedIndex = project.StaticLink switch { null => 0, true => 1, false => 2 };
        CompileBox.Text = project.CompileFlags;
        LinkBox.Text = project.LinkFlags;
        IncBox.Text = project.IncludeDirs;

        foreach (var f in project.Files)
        {
            var o = project.FileOptions.TryGetValue(f, out var fo) ? fo : new SourceFileOptions();
            _files[f] = new SourceFileOptions { Compile = o.Compile, Flags = o.Flags };
        }
        FileList.ItemsSource = project.Files.ToList();
        if (selectFile != null)
        {
            var rel = project.Relative(selectFile);
            FileList.SelectedItem = project.Files.FirstOrDefault(f => string.Equals(f, rel, StringComparison.OrdinalIgnoreCase));
            Tabs.SelectedItem = FilesTab;
        }
        else if (project.Files.Count > 0) FileList.SelectedIndex = 0;
        UpdateFileFields();
    }

    void BuildBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        BuildHint.Text = BuildBox.SelectedIndex switch
        {
            1 => "编译时自动生成 Makefile.win（带 -MMD 头文件依赖）并调用 mingw32-make -f Makefile.win MODE=release|debug。",
            2 => "自动生成 CMakeLists.txt（如果项目中已有非本 IDE 生成的 CMakeLists.txt 则直接使用），在 build/release 或 build/debug 中用 MinGW Makefiles 生成器构建。需要安装 CMake。",
            _ => "由 IDE 直接调用 gcc/g++：用 -MMD 生成头文件依赖，只重新编译修改过的源文件（或其包含的头文件被修改）；编译选项改变时自动重编。F12 全部重新编译。",
        };
    }

    void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateFileFields();

    void UpdateFileFields()
    {
        _loading = true;
        var f = FileList.SelectedItem as string;
        bool has = f != null && _files.ContainsKey(f);
        FileCompile.IsEnabled = FileFlags.IsEnabled = has && SourceKinds.IsCompilable(f!);
        FileCompile.IsChecked = has && _files[f!].Compile;
        FileFlags.Text = has ? _files[f!].Flags : "";
        _loading = false;
    }

    void FileField_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || FileList.SelectedItem is not string f || !_files.TryGetValue(f, out var o)) return;
        o.Compile = FileCompile.IsChecked == true;
        o.Flags = FileFlags.Text.Trim();
    }

    static string Val(ComboBox c) => c.SelectedItem as string is { } s && s != Follow ? s : "";

    void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NameBox.Text)) { MessageBox.Show(this, "项目名称不能为空。", "项目选项", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        _p.Name = NameBox.Text.Trim();
        _p.OutputName = OutputBox.Text.Trim();
        _p.RunArguments = ArgsBox.Text.Trim();
        _p.WorkingDirectory = WorkDirBox.Text.Trim();
        _p.BuildSystem = (BuildSystem)Math.Max(0, BuildBox.SelectedIndex);
        _p.CompilerSet = SetBox.SelectedIndex > 0 ? SetBox.SelectedItem as string ?? "" : "";
        _p.CppStandard = Val(CppStdBox);
        _p.CStandard = Val(CStdBox);
        _p.OptimizeLevel = Val(OptBox);
        _p.StaticLink = StaticBox.SelectedIndex switch { 1 => true, 2 => false, _ => null };
        _p.CompileFlags = CompileBox.Text.Trim();
        _p.LinkFlags = LinkBox.Text.Trim();
        _p.IncludeDirs = IncBox.Text.Trim();
        _p.FileOptions.Clear();
        foreach (var (f, o) in _files)
            if (!o.Compile || !string.IsNullOrWhiteSpace(o.Flags)) _p.FileOptions[f] = o;
        DialogResult = true;
    }
}
