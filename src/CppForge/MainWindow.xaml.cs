using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CppForge.CodeModel;
using CppForge.Dialogs;
using CppForge.Editor;
using CppForge.Models;
using CppForge.Services;
using Microsoft.Win32;

namespace CppForge;

public partial class MainWindow : Window
{
    AppSettings _settings;
    readonly List<EditorTab> _tabs = new();
    CppProject? _project;
    string? _folder;
    FindReplaceWindow? _find;
    bool _busy;
    Process? _runProcess;
    GdbSession? _gdb;
    EditorTab? _debugTab;
    string _runArgs = "";
    GridLength _sideWidth = new(240), _bottomHeight = new(230);
    readonly CodeEngine _engine = new();
    readonly MarkStore _marks = MarkStore.Load();
    readonly ObservableCollection<WatchEntry> _watches = new();
    bool _loadingSets;

    public MainWindow(string[] args)
    {
        _settings = AppSettings.Load();
        App.ApplyTheme(_settings.Theme);
        InitializeComponent();
        InitCodeFeatures();
        TitleBar.Hook(this, () => _settings.Theme != "Light");
        Width = Math.Max(MinWidth, _settings.WindowWidth);
        Height = Math.Max(MinHeight, _settings.WindowHeight);
        if (_settings.WindowMaximized) WindowState = WindowState.Maximized;

        PreviewKeyDown += OnGlobalKey;
        Closing += OnClosing;
        Drop += OnDrop;
        AllowDrop = true;

        UpdateThemeMenu();
        WhitespaceMenu.IsChecked = _settings.ShowWhitespace;
        RefreshRecentList();
        RefreshCompilerSets();
        foreach (var w in _settings.Watches) _watches.Add(new WatchEntry { Name = w, Value = "（未调试）" });
        WatchList.ItemsSource = _watches;
        MemSizeBox.ItemsSource = new[] { 64, 128, 256, 512, 1024 };
        MemSizeBox.SelectedItem = 128;
        RefreshBookmarkList();
        RefreshBreakpointList();
        UpdateUi();
        Loaded += (_, _) =>
        {
            foreach (var a in args)
            {
                if (a.EndsWith(CppProject.Extension, StringComparison.OrdinalIgnoreCase)) OpenProject(a);
                else if (File.Exists(a)) OpenFile(a);
            }
            var dir = CompilerService.BinDir(_settings.Set);
            if (CompilerService.IsAvailable(_settings.Set))
                SetStatus($"就绪 · {_settings.Set.Name}：{dir}", "Msg.Ok");
            else
                SetStatus("未找到 MinGW 编译器，请在 工具 → 选项 中设置", "Msg.Warning");
        };
    }

    // ================= 基础 =================

    EditorTab? Current => (DocTabs.SelectedItem as TabItem)?.Tag as EditorTab;

    void SetStatus(string text, string brushKey = "Msg.Ok")
    {
        StatusText.Text = text;
        StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brushKey);
    }

    void UpdateTitle()
    {
        var cur = Current;
        var parts = new List<string>();
        if (cur != null) parts.Add((cur.IsModified ? "● " : "") + (cur.FilePath ?? cur.DisplayName));
        if (_project != null) parts.Add($"[{_project.Name}]");
        parts.Add("铸码 C++");
        Title = string.Join(" - ", parts);
    }

    void UpdateUi()
    {
        Welcome.Visibility = _tabs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ModeText.Text = _project != null ? $"项目：{_project.Name}" : _folder != null ? "文件夹 · 单文件编译" : "单文件模式";
        bool debugging = _gdb != null;
        bool paused = debugging && !_gdb!.IsRunning;
        BtnStepOver.IsEnabled = BtnStepInto.IsEnabled = BtnStepOut.IsEnabled = paused;
        BtnPause.IsEnabled = debugging && _gdb!.IsRunning;
        CompilerSetBox.IsEnabled = !_busy && !debugging;
        BtnDebugStop.IsEnabled = debugging;
        BtnCompile.IsEnabled = BtnCompileRun.IsEnabled = !_busy && !debugging;
        BtnRun.IsEnabled = !_busy && !debugging;
        BtnStopRun.IsEnabled = _runProcess is { HasExited: false };
        BtnDebug.ToolTip = debugging ? "继续 (F5)" : "开始调试 (F5)";
        UpdateTitle();
        UpdateCaretInfo();
    }

    void UpdateCaretInfo()
    {
        var cur = Current;
        if (cur == null) { CaretText.Text = EncodingText.Text = LangText.Text = ""; return; }
        var c = cur.Editor.TextArea.Caret;
        var sel = cur.Editor.SelectionLength;
        CaretText.Text = $"行 {c.Line}, 列 {c.Column}" + (sel > 0 ? $"（已选 {sel}）" : "") + $" · 共 {cur.Editor.LineCount} 行";
        EncodingText.Text = cur.EncodingName;
        var path = cur.FilePath ?? cur.DisplayName;
        LangText.Text = SourceKinds.IsC(path) ? "C" : Path.GetExtension(path).ToLowerInvariant() is ".h" or ".hpp" ? "C/C++ 头文件" : "C++";
    }

    void Log(string line) => Dispatcher.BeginInvoke(() =>
    {
        LogBox.AppendText(line + Environment.NewLine);
        LogBox.ScrollToEnd();
    });

    void Output(string line) => Dispatcher.BeginInvoke(() =>
    {
        OutputBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
        OutputBox.ScrollToEnd();
    });

    void DebugLog(string line)
    {
        DebugLogBox.AppendText(line + Environment.NewLine);
        if (DebugLogBox.LineCount > 3000) DebugLogBox.Text = DebugLogBox.Text[^60000..];
        DebugLogBox.ScrollToEnd();
    }

    void ShowBottom(TabItem tab)
    {
        if (!ViewBottomMenu.IsChecked) { ViewBottomMenu.IsChecked = true; ApplyPanelVisibility(); }
        BottomTabs.SelectedItem = tab;
    }

    // ================= 全局快捷键 =================

    void OnGlobalKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mod = Keyboard.Modifiers;
        bool handled = true;
        switch (key, mod)
        {
            case (Key.F9, ModifierKeys.None): _ = CompileAsync(); break;
            case (Key.F10, ModifierKeys.None): _ = RunAsync(); break;
            case (Key.F11, ModifierKeys.None): _ = CompileAndRunAsync(); break;
            case (Key.F12, ModifierKeys.None): _ = CompileAsync(rebuild: true); break;
            case (Key.F5, ModifierKeys.None): _ = DebugAsync(); break;
            case (Key.F6, ModifierKeys.None): PauseDebug(); break;
            case (Key.F6, ModifierKeys.Shift): RenameSymbol(); break;
            case (Key.F10, ModifierKeys.Control): RunToCursor(); break;
            case (Key.F2, ModifierKeys.Control): ToggleBookmarkAtCaret(); break;
            case (Key.F2, ModifierKeys.None): GotoBookmark(true); break;
            case (Key.F2, ModifierKeys.Shift): GotoBookmark(false); break;
            case (Key.F, ModifierKeys.Control | ModifierKeys.Shift): ShowFindInFiles(); break;
            case (Key.F5, ModifierKeys.Shift): StopDebug(); break;
            case (Key.F7, ModifierKeys.None): _gdb?.StepOver(); break;
            case (Key.F8, ModifierKeys.None): _gdb?.StepInto(); break;
            case (Key.F8, ModifierKeys.Shift): _gdb?.StepOut(); break;
            case (Key.F4, ModifierKeys.None): ToggleBreakpointAtCaret(); break;
            case (Key.F3, ModifierKeys.None): FindNext(true); break;
            case (Key.F3, ModifierKeys.Shift): FindNext(false); break;
            case (Key.N, ModifierKeys.Control): NewFile(); break;
            case (Key.O, ModifierKeys.Control): OpenFileDialogAndOpen(); break;
            case (Key.S, ModifierKeys.Control): Save(Current); break;
            case (Key.S, ModifierKeys.Control | ModifierKeys.Shift): SaveAs(Current); break;
            case (Key.S, ModifierKeys.Control | ModifierKeys.Alt): SaveAll(); break;
            case (Key.W, ModifierKeys.Control): if (Current != null) CloseTab(Current); break;
            case (Key.F, ModifierKeys.Control): ShowFind(false); break;
            case (Key.H, ModifierKeys.Control): ShowFind(true); break;
            case (Key.G, ModifierKeys.Control): GoToLine(); break;
            case (Key.D, ModifierKeys.Control): Current?.DuplicateLine(); break;
            case (Key.OemQuestion, ModifierKeys.Control):
            case (Key.Divide, ModifierKeys.Control): Current?.ToggleComment(); break;
            case (Key.A, ModifierKeys.Control | ModifierKeys.Shift): _ = FormatCurrentAsync(); break;
            case (Key.OemPlus, ModifierKeys.Control):
            case (Key.Add, ModifierKeys.Control): Zoom(1); break;
            case (Key.OemMinus, ModifierKeys.Control):
            case (Key.Subtract, ModifierKeys.Control): Zoom(-1); break;
            case (Key.Tab, ModifierKeys.Control): CycleTab(1); break;
            case (Key.Tab, ModifierKeys.Control | ModifierKeys.Shift): CycleTab(-1); break;
            default: handled = false; break;
        }
        // 编辑类快捷键只在焦点位于编辑器时由本窗口处理，避免影响文本框
        if (handled && Keyboard.FocusedElement is TextBox && key is Key.D or Key.OemQuestion or Key.Divide or Key.A or Key.F2) handled = false;
        if (handled) e.Handled = true;
    }

    void CycleTab(int d)
    {
        if (DocTabs.Items.Count < 2) return;
        int i = (DocTabs.SelectedIndex + d + DocTabs.Items.Count) % DocTabs.Items.Count;
        DocTabs.SelectedIndex = i;
    }

    void Zoom(int d)
    {
        _settings.FontSize = Math.Clamp(_settings.FontSize + d, 8, 48);
        foreach (var t in _tabs) t.ApplySettings(_settings);
        SetStatus($"字号 {_settings.FontSize}");
    }

    // ================= 文件 =================

    EditorTab AddTab(EditorTab tab)
    {
        tab.CloseRequested += t => CloseTab(t);
        tab.StateChanged += _ => UpdateTitle();
        tab.CaretMoved += t => { if (t == Current) UpdateCaretInfo(); };
        tab.BreakpointToggled += OnBreakpointToggled;
        tab.CommandRequested += OnEditorCommand;
        tab.NavigateRequested += (t, off) => NavigateToDefinition(t, off, false);
        tab.HoverEvalRequested += OnHoverEval;
        tab.Reparsed += OnTabReparsed;
        tab.MarksChanged += _ => { RefreshBookmarkList(); RefreshBreakpointList(); };
        tab.IsDebugging = () => _gdb != null && !_gdb.IsRunning;
        _tabs.Add(tab);
        DocTabs.Items.Add(tab.Tab);
        DocTabs.SelectedItem = tab.Tab;
        UpdateUi();
        Dispatcher.BeginInvoke(() => tab.Editor.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        return tab;
    }

    void NewFile()
    {
        var tab = AddTab(new EditorTab(_settings, null, _engine, _marks));
        var tpl = _settings.NewFileTemplate.Replace("\r\n", "\n");
        int caret = tpl.IndexOf("$0", StringComparison.Ordinal);
        tab.Editor.Document.Text = tpl.Replace("$0", "");
        tab.Editor.Document.UndoStack.ClearAll();
        tab.Editor.Document.UndoStack.MarkAsOriginalFile();
        tab.Editor.CaretOffset = caret >= 0 ? caret : 0;
    }

    public EditorTab? OpenFile(string path, bool remember = true)
    {
        path = Path.GetFullPath(path);
        var existing = _tabs.FirstOrDefault(t => string.Equals(t.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            DocTabs.SelectedItem = existing.Tab;
            return existing;
        }
        if (!File.Exists(path))
        {
            MessageBox.Show(this, $"文件不存在：\n{path}", "打开文件", MessageBoxButton.OK, MessageBoxImage.Warning);
            _settings.RecentFiles.Remove(path);
            RefreshRecentList();
            return null;
        }
        if (new FileInfo(path).Length > 20 * 1024 * 1024)
        {
            MessageBox.Show(this, "文件太大（超过 20 MB），无法打开。", "打开文件", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        // 替换空白的未命名标签
        var blank = _tabs.Count == 1 && _tabs[0].FilePath == null && !_tabs[0].IsModified ? _tabs[0] : null;
        var tab = AddTab(new EditorTab(_settings, path, _engine, _marks));
        if (blank != null) CloseTab(blank);
        IndexIncludes(tab);
        if (remember)
        {
            _settings.PushRecent(_settings.RecentFiles, path);
            _settings.Save();
            RefreshRecentList();
        }
        return tab;
    }

    void OpenFileDialogAndOpen()
    {
        var dlg = new OpenFileDialog
        {
            Title = "打开文件",
            Filter = "C/C++ 源文件 (*.c;*.cpp;*.cc;*.cxx;*.h;*.hpp)|*.c;*.cpp;*.cc;*.cxx;*.h;*.hpp|铸码项目 (*.cfproj)|*.cfproj|文本文件 (*.txt;*.in;*.out)|*.txt;*.in;*.out|所有文件 (*.*)|*.*",
            Multiselect = true,
        };
        if (dlg.ShowDialog(this) != true) return;
        foreach (var f in dlg.FileNames)
        {
            if (f.EndsWith(CppProject.Extension, StringComparison.OrdinalIgnoreCase)) OpenProject(f);
            else OpenFile(f);
        }
    }

    bool Save(EditorTab? tab)
    {
        if (tab == null) return false;
        if (tab.FilePath == null) return SaveAs(tab);
        try
        {
            tab.SaveAs(tab.FilePath);
            SetStatus($"已保存 {tab.FilePath}");
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "保存失败：" + ex.Message, "保存", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    bool SaveAs(EditorTab? tab)
    {
        if (tab == null) return false;
        var dlg = new SaveFileDialog
        {
            Title = "另存为",
            FileName = tab.FilePath != null ? Path.GetFileName(tab.FilePath) : tab.DisplayName,
            InitialDirectory = tab.FilePath != null ? Path.GetDirectoryName(tab.FilePath) : _project?.Folder ?? _folder ?? "",
            Filter = "C++ 源文件 (*.cpp)|*.cpp|C 源文件 (*.c)|*.c|头文件 (*.h;*.hpp)|*.h;*.hpp|所有文件 (*.*)|*.*",
            DefaultExt = ".cpp",
        };
        if (dlg.ShowDialog(this) != true) return false;
        try
        {
            tab.SaveAs(dlg.FileName);
            _settings.PushRecent(_settings.RecentFiles, tab.FilePath!);
            _settings.Save();
            RefreshRecentList();
            UpdateUi();
            if (_folder != null && tab.FilePath!.StartsWith(_folder, StringComparison.OrdinalIgnoreCase)) RefreshTree();
            SetStatus($"已保存 {tab.FilePath}");
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "保存失败：" + ex.Message, "另存为", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    bool SaveAll()
    {
        foreach (var t in _tabs.Where(t => t.IsModified).ToList())
        {
            DocTabs.SelectedItem = t.Tab;
            if (!Save(t)) return false;
        }
        return true;
    }

    /// <summary>关闭前询问保存。返回 false 表示用户取消。</summary>
    bool ConfirmClose(EditorTab tab)
    {
        if (!tab.IsModified) return true;
        DocTabs.SelectedItem = tab.Tab;
        var r = MessageBox.Show(this, $"“{tab.DisplayName}”已修改，是否保存？", "铸码 C++", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (r == MessageBoxResult.Cancel) return false;
        if (r == MessageBoxResult.Yes) return Save(tab);
        return true;
    }

    bool CloseTab(EditorTab tab)
    {
        if (!ConfirmClose(tab)) return false;
        if (tab == _debugTab) _debugTab = null;
        tab.SyncMarks();
        _tabs.Remove(tab);
        DocTabs.Items.Remove(tab.Tab);
        if (tab.FilePath == null || !IsInWorkspace(tab.FilePath)) _engine.Index.Remove(tab.EnginePath);
        else if (File.Exists(tab.FilePath)) IndexFileFromDisk(tab.FilePath);
        UpdateUi();
        return true;
    }

    bool CloseAll()
    {
        foreach (var t in _tabs.ToList())
            if (!CloseTab(t)) return false;
        return true;
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        foreach (var f in files)
        {
            if (Directory.Exists(f)) OpenFolder(f);
            else if (f.EndsWith(CppProject.Extension, StringComparison.OrdinalIgnoreCase)) OpenProject(f);
            else OpenFile(f);
        }
    }

    void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        foreach (var t in _tabs.Where(t => t.IsModified).ToList())
        {
            if (!ConfirmClose(t)) { e.Cancel = true; return; }
        }
        StopDebug();
        foreach (var t in _tabs) t.SyncMarks();
        _marks.Save();
        _settings.Watches = _watches.Select(w => w.Name).ToList();
        _settings.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal) { _settings.WindowWidth = Width; _settings.WindowHeight = Height; }
        _settings.Save();
        if (_find != null) { _find.AllowClose = true; _find.Close(); }
    }

    void RefreshRecentList()
    {
        var items = _settings.RecentProjects.Take(3).Concat(_settings.RecentFiles.Take(7)).ToList();
        RecentList.ItemsSource = items;
        RecentHeader.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void RecentItem_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string p) return;
        if (p.EndsWith(CppProject.Extension, StringComparison.OrdinalIgnoreCase)) OpenProject(p);
        else OpenFile(p);
    }

    void FillRecentMenu(MenuItem menu, List<string> list, Action<string> open)
    {
        menu.Items.Clear();
        if (list.Count == 0) { menu.Items.Add(new MenuItem { Header = "（无）", IsEnabled = false }); return; }
        int i = 1;
        foreach (var p in list.ToList())
        {
            var mi = new MenuItem { Header = $"_{i++} {p}" };
            var path = p;
            mi.Click += (_, _) => open(path);
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        var clear = new MenuItem { Header = "清空列表" };
        clear.Click += (_, _) => { list.Clear(); _settings.Save(); RefreshRecentList(); };
        menu.Items.Add(clear);
    }

    // ================= 项目 / 文件夹 =================

    void OpenProject(string path)
    {
        try
        {
            if (_project != null && !CloseProject()) return;
            _project = CppProject.Load(path);
            _folder = null;
            _runArgs = _project.RunArguments;
            _settings.PushRecent(_settings.RecentProjects, _project.FilePath);
            _settings.Save();
            RefreshRecentList();
            RefreshTree();
            IndexWorkspace();
            foreach (var f in _project.Files.Take(8))
            {
                var full = _project.FullPath(f);
                if (File.Exists(full) && SourceKinds.IsCompilable(full)) { OpenFile(full, false); break; }
            }
            SetStatus($"已打开项目 {_project.Name}");
            UpdateUi();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "无法打开项目：" + ex.Message, "打开项目", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    bool CloseProject()
    {
        if (_project == null) return true;
        var files = _tabs.Where(t => t.FilePath != null && _project.Contains(t.FilePath)).ToList();
        foreach (var t in files) if (!CloseTab(t)) return false;
        try { _project.Save(); } catch { }
        _project = null;
        _runArgs = "";
        IndexWorkspace();
        RefreshTree();
        UpdateUi();
        return true;
    }

    void NewProject()
    {
        var name = InputDialog.Ask(this, "新建项目", "项目名称（将创建同名文件夹）：", "MyProject");
        if (string.IsNullOrWhiteSpace(name)) return;
        name = string.Concat(name.Trim().Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
        if (name.Length == 0) return;
        var dlg = new OpenFolderDialog { Title = "选择项目存放位置" };
        if (dlg.ShowDialog(this) != true) return;
        var folder = Path.Combine(dlg.FolderName, name);
        try
        {
            if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            {
                if (MessageBox.Show(this, $"文件夹已存在且不为空：\n{folder}\n仍要在其中创建项目吗？", "新建项目", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;
            }
            Directory.CreateDirectory(folder);
            var main = Path.Combine(folder, "main.cpp");
            if (!File.Exists(main)) File.WriteAllText(main, _settings.NewFileTemplate.Replace("$0", "").Replace("\r\n", "\n").Replace("\n", Environment.NewLine), new System.Text.UTF8Encoding(false));
            var p = new CppProject { Name = name, FilePath = Path.Combine(folder, name + CppProject.Extension) };
            p.Files.Add("main.cpp");
            p.Save();
            OpenProject(p.FilePath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "创建项目失败：" + ex.Message, "新建项目", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void OpenFolder(string folder)
    {
        if (_project != null && !CloseProject()) return;
        _folder = Path.GetFullPath(folder);
        RefreshTree();
        IndexWorkspace();
        UpdateUi();
    }

    void RefreshTree()
    {
        FileTree.Items.Clear();
        if (_project != null)
        {
            FileTree.Items.Add(FileNode.FromProject(_project));
            SideHeader.Text = "项目";
        }
        else if (_folder != null && Directory.Exists(_folder))
        {
            FileTree.Items.Add(FileNode.FromDirectory(_folder));
            SideHeader.Text = "文件夹";
        }
        else SideHeader.Text = "资源管理器";
        TreeEmpty.Visibility = FileTree.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    FileNode? SelectedNode => FileTree.SelectedItem as FileNode;

    void FileTree_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectedNode is { IsDirectory: false } n && e.OriginalSource is FrameworkElement) { OpenFile(n.FullPath); e.Handled = true; }
    }

    void FileTree_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SelectedNode is { IsDirectory: false } n) OpenFile(n.FullPath);
    }

    void AddFileToProject(string full)
    {
        if (_project == null) return;
        _project.Add(full);
        _project.Save();
        RefreshTree();
    }

    // ================= 查找 =================

    void ShowFind(bool replace)
    {
        if (Current == null) return;
        _find ??= new FindReplaceWindow(() => Current?.Editor) { Owner = this };
        TitleBar.Apply(_find, _settings.Theme != "Light");
        _find.ShowFor(Current.Editor.SelectedText, replace);
    }

    void FindNext(bool forward)
    {
        if (_find == null) { ShowFind(false); return; }
        _find.FindNext(forward);
    }

    void GoToLine()
    {
        var cur = Current;
        if (cur == null) return;
        var s = InputDialog.Ask(this, "跳转到行", $"行号（1 - {cur.Editor.LineCount}）：", cur.Editor.TextArea.Caret.Line.ToString());
        if (s != null && int.TryParse(s.Trim(), out var line)) cur.GoTo(line);
    }

    // ================= 视图 / 设置 =================

    void ApplyPanelVisibility()
    {
        if (ViewSideMenu.IsChecked)
        {
            if (SideCol.Width.Value < 40) SideCol.Width = _sideWidth;
            SideSplitCol.Width = new GridLength(1);
        }
        else
        {
            if (SideCol.Width.Value >= 40) _sideWidth = SideCol.Width;
            SideCol.Width = new GridLength(0);
            SideSplitCol.Width = new GridLength(0);
        }
        if (ViewBottomMenu.IsChecked)
        {
            if (BottomRow.Height.Value < 40) BottomRow.Height = _bottomHeight;
            BottomSplitRow.Height = new GridLength(1);
        }
        else
        {
            if (BottomRow.Height.Value >= 40) _bottomHeight = BottomRow.Height;
            BottomRow.Height = new GridLength(0);
            BottomSplitRow.Height = new GridLength(0);
        }
    }

    void SetTheme(string theme)
    {
        _settings.Theme = theme;
        App.ApplyTheme(theme);
        foreach (var t in _tabs) t.ApplySettings(_settings);
        RefreshTree();
        UpdateThemeMenu();
        _settings.Save();
    }

    void UpdateThemeMenu()
    {
        DarkMenu.IsChecked = _settings.Theme != "Light";
        LightMenu.IsChecked = _settings.Theme == "Light";
    }

    void OpenSettings(string? page = null)
    {
        var dlg = new SettingsWindow(_settings, page) { Owner = this };
        TitleBar.Hook(dlg, () => _settings.Theme != "Light");
        if (dlg.ShowDialog() != true) return;
        var old = _settings;
        _settings = dlg.Result;
        _settings.RecentFiles = old.RecentFiles;
        _settings.RecentProjects = old.RecentProjects;
        _settings.Watches = _watches.Select(w => w.Name).ToList();
        _settings.Save();
        if (old.Theme != _settings.Theme) SetTheme(_settings.Theme);
        foreach (var t in _tabs) t.ApplySettings(_settings);
        WhitespaceMenu.IsChecked = _settings.ShowWhitespace;
        RefreshCompilerSets();
        bool ok = CompilerService.IsAvailable(_settings.Set);
        SetStatus(ok ? "设置已保存" : "设置已保存，但当前编译器配置找不到 g++", ok ? "Msg.Ok" : "Msg.Warning");
    }

    string? CurrentFolder() => Current?.FilePath != null ? Path.GetDirectoryName(Current.FilePath) : _project?.Folder ?? _folder;

    // ================= 菜单事件 =================

    void New_Click(object sender, RoutedEventArgs e) => NewFile();
    void NewProject_Click(object sender, RoutedEventArgs e) => NewProject();
    void Open_Click(object sender, RoutedEventArgs e) => OpenFileDialogAndOpen();
    void OpenProject_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "打开项目", Filter = "铸码项目 (*.cfproj)|*.cfproj" };
        if (dlg.ShowDialog(this) == true) OpenProject(dlg.FileName);
    }
    void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "打开文件夹" };
        if (dlg.ShowDialog(this) == true) OpenFolder(dlg.FolderName);
    }
    void RecentFiles_Opened(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource == RecentFilesMenu) FillRecentMenu(RecentFilesMenu, _settings.RecentFiles, p => OpenFile(p));
    }
    void RecentProjects_Opened(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource == RecentProjectsMenu) FillRecentMenu(RecentProjectsMenu, _settings.RecentProjects, OpenProject);
    }
    void Save_Click(object sender, RoutedEventArgs e) => Save(Current);
    void SaveAs_Click(object sender, RoutedEventArgs e) => SaveAs(Current);
    void SaveAll_Click(object sender, RoutedEventArgs e) => SaveAll();
    void Close_Click(object sender, RoutedEventArgs e) { if (Current != null) CloseTab(Current); }
    void CloseAll_Click(object sender, RoutedEventArgs e) => CloseAll();
    void CloseProject_Click(object sender, RoutedEventArgs e) { CloseProject(); _folder = null; RefreshTree(); UpdateUi(); }
    void Exit_Click(object sender, RoutedEventArgs e) => Close();

    void Undo_Click(object sender, RoutedEventArgs e) => Current?.Editor.Undo();
    void Redo_Click(object sender, RoutedEventArgs e) => Current?.Editor.Redo();
    void Cut_Click(object sender, RoutedEventArgs e) => Current?.Editor.Cut();
    void Copy_Click(object sender, RoutedEventArgs e) => Current?.Editor.Copy();
    void Paste_Click(object sender, RoutedEventArgs e) => Current?.Editor.Paste();
    void SelectAll_Click(object sender, RoutedEventArgs e) => Current?.Editor.SelectAll();
    void Comment_Click(object sender, RoutedEventArgs e) => Current?.ToggleComment();
    void Duplicate_Click(object sender, RoutedEventArgs e) => Current?.DuplicateLine();
    void Format_Click(object sender, RoutedEventArgs e) => _ = FormatCurrentAsync();
    void Rename_Click(object sender, RoutedEventArgs e) => RenameSymbol();
    void ParamTip_Click(object sender, RoutedEventArgs e) { if (Current is { } t) { t.Editor.Focus(); t.ShowSignature(); } }
    void ToggleBookmark_Click(object sender, RoutedEventArgs e) => ToggleBookmarkAtCaret();
    void NextBookmark_Click(object sender, RoutedEventArgs e) => GotoBookmark(true);
    void PrevBookmark_Click(object sender, RoutedEventArgs e) => GotoBookmark(false);
    void ClearBookmarks_Click(object sender, RoutedEventArgs e) => Current?.ClearBookmarks();
    void FindInFiles_Click(object sender, RoutedEventArgs e) => ShowFindInFiles();
    void GotoDef_Click(object sender, RoutedEventArgs e) { if (Current is { } t) NavigateToDefinition(t, t.Editor.CaretOffset, false); }
    void GotoDecl_Click(object sender, RoutedEventArgs e) { if (Current is { } t) NavigateToDefinition(t, t.Editor.CaretOffset, true); }
    void ShowOutline_Click(object sender, RoutedEventArgs e) { if (!ViewSideMenu.IsChecked) { ViewSideMenu.IsChecked = true; ApplyPanelVisibility(); } SideTabs.SelectedItem = OutlineTab; }
    void ShowTodo_Click(object sender, RoutedEventArgs e) { RefreshTodo(); ShowBottom(TodoTab); }
    void ShowBookmarks_Click(object sender, RoutedEventArgs e) { RefreshBookmarkList(); ShowBottom(BookmarkTab); }
    void Whitespace_Click(object sender, RoutedEventArgs e) { _settings.ShowWhitespace = WhitespaceMenu.IsChecked; foreach (var t in _tabs) t.ApplySettings(_settings); _settings.Save(); }
    void SettingsCompiler_Click(object sender, RoutedEventArgs e) => OpenSettings("compiler");
    void SettingsSnippets_Click(object sender, RoutedEventArgs e) => OpenSettings("snippets");
    void Complete_Click(object sender, RoutedEventArgs e) => Current?.TryShowCompletion(true);

    void Find_Click(object sender, RoutedEventArgs e) => ShowFind(false);
    void Replace_Click(object sender, RoutedEventArgs e) => ShowFind(true);
    void FindNext_Click(object sender, RoutedEventArgs e) => FindNext(true);
    void FindPrev_Click(object sender, RoutedEventArgs e) => FindNext(false);
    void GoToLine_Click(object sender, RoutedEventArgs e) => GoToLine();

    void ToggleSide_Click(object sender, RoutedEventArgs e) => ApplyPanelVisibility();
    void ToggleBottom_Click(object sender, RoutedEventArgs e) => ApplyPanelVisibility();
    void DarkTheme_Click(object sender, RoutedEventArgs e) => SetTheme("Dark");
    void LightTheme_Click(object sender, RoutedEventArgs e) => SetTheme("Light");
    void ZoomIn_Click(object sender, RoutedEventArgs e) => Zoom(1);
    void ZoomOut_Click(object sender, RoutedEventArgs e) => Zoom(-1);

    void ProjectNewFile_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null) { MessageBox.Show(this, "请先新建或打开一个项目。", "项目", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        var name = InputDialog.Ask(this, "新建文件", "文件名（例如 util.cpp、util.h）：", "untitled.cpp");
        if (string.IsNullOrWhiteSpace(name)) return;
        var full = Path.GetFullPath(Path.Combine(_project.Folder, name.Trim()));
        try
        {
            if (!File.Exists(full))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                var guard = Path.GetFileNameWithoutExtension(full).ToUpperInvariant() + "_H";
                var content = Path.GetExtension(full).ToLowerInvariant() is ".h" or ".hpp"
                    ? $"#ifndef {guard}\n#define {guard}\n\n\n\n#endif // {guard}\n"
                    : "";
                File.WriteAllText(full, content.Replace("\n", Environment.NewLine), new System.Text.UTF8Encoding(false));
            }
            AddFileToProject(full);
            OpenFile(full, false);
        }
        catch (Exception ex) { MessageBox.Show(this, "创建失败：" + ex.Message, "新建文件", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    void ProjectAddFile_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null) { MessageBox.Show(this, "请先新建或打开一个项目。", "项目", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        var dlg = new OpenFileDialog
        {
            Title = "添加文件到项目", Multiselect = true, InitialDirectory = _project.Folder,
            Filter = "C/C++ 文件|*.c;*.cpp;*.cc;*.cxx;*.h;*.hpp|所有文件|*.*",
        };
        if (dlg.ShowDialog(this) != true) return;
        foreach (var f in dlg.FileNames) _project.Add(f);
        _project.Save();
        RefreshTree();
    }

    void ProjectAddCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Current?.FilePath == null) return;
        AddFileToProject(Current.FilePath);
    }

    void ProjectRemoveCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || Current?.FilePath == null) return;
        _project.Remove(Current.FilePath);
        _project.Save();
        RefreshTree();
    }

    void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    void TreeFileOptions_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || SelectedNode is not { IsDirectory: false } n) return;
        if (!_project.Contains(n.FullPath)) { MessageBox.Show(this, "该文件不在项目中。", "文件编译选项", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        OpenProjectOptions(n.FullPath);
    }

    void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (Current?.FilePath is { } f) Process.Start("explorer.exe", $"/select,\"{f}\"");
        else if (CurrentFolder() is { } d) Process.Start("explorer.exe", $"\"{d}\"");
    }

    void Terminal_Click(object sender, RoutedEventArgs e)
    {
        var dir = CurrentFolder() ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var psi = new ProcessStartInfo("cmd.exe") { WorkingDirectory = dir, UseShellExecute = false };
        var bin = CompilerService.BinDir(_settings.Set);
        if (bin != "") psi.Environment["PATH"] = bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        Process.Start(psi);
    }

    void ConfigDir_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppSettings.Folder);
        Process.Start("explorer.exe", $"\"{AppSettings.Folder}\"");
    }

    void Shortcuts_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "F9  编译（增量）\nF10  运行\nF11  编译并运行\nF12  全部重新编译\n\n" +
        "F5  开始调试 / 继续\nF6  暂停\nShift+F5  停止调试\nF7  单步跳过\nF8  单步进入\nShift+F8  单步跳出\nCtrl+F10  运行到光标处\nF4  切换断点（右键断点栏可设条件）\n\n" +
        "Ctrl+N 新建 · Ctrl+O 打开 · Ctrl+S 保存 · Ctrl+Shift+S 另存为 · Ctrl+W 关闭\n" +
        "Ctrl+F 查找 · Ctrl+H 替换 · F3 查找下一个 · Ctrl+Shift+F 在文件中查找 · Ctrl+G 跳转到行\n" +
        "Ctrl+单击 跳转到定义 · Shift+F6 重命名符号\n" +
        "Ctrl+F2 切换书签 · F2 / Shift+F2 下一个/上一个书签\n" +
        "Ctrl+/ 注释 · Ctrl+D 复制行 · Ctrl+Shift+A 格式化代码 · Ctrl+Space 补全 · Ctrl+Shift+Space 参数提示\n" +
        "Ctrl+= / Ctrl+- 缩放字体 · Ctrl+Tab 切换标签",
        "快捷键一览", MessageBoxButton.OK, MessageBoxImage.Information);

    void About_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "铸码 C++  1.1\n\n一个用 C# WPF 编写的轻量级 C/C++ 集成开发环境，\n参考小熊猫 C++（RedPanda-CPP / Dev-C++）的使用方式。\n\n" +
        "编辑器：AvalonEdit\n代码解析：内置 C/C++ 解析器\n编译器：MinGW-w64 GCC（内置增量编译 / Makefile / CMake）\n调试器：GDB/MI",
        "关于 铸码 C++", MessageBoxButton.OK, MessageBoxImage.Information);

    void RefreshTree_Click(object sender, RoutedEventArgs e) => RefreshTree();
    void TreeOpen_Click(object sender, RoutedEventArgs e) { if (SelectedNode is { IsDirectory: false } n) OpenFile(n.FullPath); }
    void TreeRemove_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null || SelectedNode is not { IsDirectory: false } n) return;
        _project.Remove(n.FullPath);
        _project.Save();
        RefreshTree();
    }
    void TreeReveal_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedNode is { } n) Process.Start("explorer.exe", n.IsDirectory && !n.IsProjectRoot ? $"\"{n.FullPath}\"" : $"/select,\"{n.FullPath}\"");
    }

    void DocTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != DocTabs) return;
        UpdateTitle();
        UpdateCaretInfo();
        if (Current is { } t) { t.Reparse(); }
        else RefreshOutline();
    }
}
