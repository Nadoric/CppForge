using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CppForge.CodeModel;
using CppForge.Dialogs;
using CppForge.Editor;
using CppForge.Models;
using CppForge.Services;

namespace CppForge;

public partial class MainWindow
{
    int _indexVersion;
    readonly System.Windows.Threading.DispatcherTimer _todoTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    List<string>? _systemIncludeDirs;

    void InitCodeFeatures()
    {
        BottomTabs.SelectionChanged += (_, e) =>
        {
            if (e.OriginalSource != BottomTabs) return;
            if (BottomTabs.SelectedItem == CpuTab) RefreshCpu();
            else if (BottomTabs.SelectedItem == TodoTab) RefreshTodo();
            else if (BottomTabs.SelectedItem == BookmarkTab) RefreshBookmarkList();
        };
        SideTabs.SelectionChanged += (_, e) => { if (e.OriginalSource == SideTabs && SideTabs.SelectedItem == OutlineTab) RefreshOutline(); };
        _todoTimer.Tick += (_, _) => { _todoTimer.Stop(); if (BottomTabs.SelectedItem == TodoTab) RefreshTodo(); };
    }

    // ================= 索引 =================

    bool IsInWorkspace(string path) =>
        _project != null ? _project.Contains(path) :
        _folder != null && Path.GetFullPath(path).StartsWith(_folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    IEnumerable<string> WorkspaceFiles()
    {
        if (_project != null) return _project.Files.Select(_project.FullPath).Where(f => SourceKinds.IsSourceOrHeader(f) && File.Exists(f));
        if (_folder != null) return FileSearch.EnumerateFiles(_folder, "*.c;*.cpp;*.cc;*.cxx;*.h;*.hpp;*.hh").Take(800);
        return Enumerable.Empty<string>();
    }

    /// <summary>后台解析项目/文件夹中所有源文件和头文件，供补全、跳转、结构面板使用。</summary>
    void IndexWorkspace()
    {
        int version = ++_indexVersion;
        var files = WorkspaceFiles().ToList();
        var open = _tabs.Select(t => (t.EnginePath, t.Editor.Document.Text)).ToList();
        _engine.Index.Clear();
        Task.Run(() =>
        {
            foreach (var f in files)
            {
                if (version != _indexVersion) return;
                if (open.Any(o => string.Equals(o.EnginePath, f, StringComparison.OrdinalIgnoreCase))) continue;
                try
                {
                    var (text, _) = EditorTab.ReadFile(f);
                    if (text.Length < 2_000_000) _engine.Index.Update(CppParser.Parse(f, text));
                }
                catch { }
            }
        }).ContinueWith(_ => Dispatcher.BeginInvoke(() =>
        {
            if (version != _indexVersion) return;
            foreach (var t in _tabs) t.Reparse();
            RefreshOutline();
            if (files.Count > 0) SetStatus($"代码解析完成：{files.Count} 个文件，{_engine.Index.Files.Sum(f => f.Symbols.Count)} 个顶层符号");
        }));
    }

    void IndexFileFromDisk(string path)
    {
        try
        {
            var (text, _) = EditorTab.ReadFile(path);
            _engine.Index.Update(CppParser.Parse(path, text));
        }
        catch { }
    }

    IEnumerable<string> IncludeDirs()
    {
        var dirs = new List<string>();
        if (_project != null)
        {
            dirs.Add(_project.Folder);
            dirs.AddRange(BuildFlags.SplitDirs(_project.IncludeDirs).Select(d => Path.GetFullPath(Path.Combine(_project.Folder, d))));
            foreach (var a in ProjectFileGenerator.SplitArgs(_project.CompileFlags).Where(a => a.StartsWith("-I") && a.Length > 2))
                dirs.Add(Path.GetFullPath(Path.Combine(_project.Folder, a[2..])));
        }
        dirs.AddRange(BuildFlags.SplitDirs(ActiveSet.IncludeDirs));
        return dirs;
    }

    /// <summary>MinGW 自带的系统头文件目录（用于 Ctrl+单击 打开 &lt;vector&gt; 等）。</summary>
    List<string> SystemIncludeDirs()
    {
        if (_systemIncludeDirs != null) return _systemIncludeDirs;
        var list = new List<string>();
        try
        {
            var bin = CompilerService.BinDir(ActiveSet);
            var root = bin.Length > 0 ? Path.GetDirectoryName(bin.TrimEnd('\\', '/')) : null;
            if (root != null)
            {
                foreach (var gccInc in Directory.GetDirectories(Path.Combine(root, "lib", "gcc"), "*", SearchOption.TopDirectoryOnly)
                             .SelectMany(t => Directory.GetDirectories(t)).OrderByDescending(x => x))
                {
                    var cpp = Path.Combine(gccInc, "include", "c++");
                    if (Directory.Exists(cpp))
                    {
                        list.Add(cpp);
                        list.AddRange(Directory.GetDirectories(cpp).Where(d => Path.GetFileName(d).Contains("mingw32")));
                    }
                    list.Add(Path.Combine(gccInc, "include"));
                    break;
                }
                foreach (var d in Directory.GetDirectories(root, "*mingw32"))
                    list.Add(Path.Combine(d, "include"));
                list.Add(Path.Combine(root, "include"));
            }
        }
        catch { }
        return _systemIncludeDirs = list.Where(Directory.Exists).ToList();
    }

    /// <summary>把当前文件 #include "..." 的用户头文件加入索引（单文件模式下也能补全头文件中的类）。</summary>
    void IndexIncludes(EditorTab tab)
    {
        var fi = tab.Reparse();
        if (fi == null || tab.FilePath == null) return;
        foreach (var inc in fi.Includes.Where(i => !i.IsSystem))
        {
            var p = CodeEngine.ResolveInclude(tab.FilePath, inc.Name, false, IncludeDirs());
            if (p != null && _engine.Index.Get(p) == null && !_tabs.Any(t => string.Equals(t.FilePath, p, StringComparison.OrdinalIgnoreCase)))
                IndexFileFromDisk(p);
        }
    }

    void OnTabReparsed(EditorTab tab)
    {
        if (tab != Current) return;
        if (SideTabs.SelectedItem == OutlineTab && OutlineScope.SelectedIndex == 0) RefreshOutline();
        _todoTimer.Stop();
        _todoTimer.Start();
    }

    // ================= 跳转 =================

    void NavigateToDefinition(EditorTab tab, int offset, bool declaration)
    {
        var text = tab.Editor.Document.Text;
        // #include 行：打开头文件
        var line = tab.Editor.Document.GetLineByOffset(Math.Min(offset, text.Length));
        var lineText = tab.Editor.Document.GetText(line);
        var m = Regex.Match(lineText, @"^\s*#\s*include\s*([<""])([^>""]+)[>""]");
        if (m.Success)
        {
            bool sys = m.Groups[1].Value == "<";
            var p = CodeEngine.ResolveInclude(tab.FilePath ?? "", m.Groups[2].Value, sys, sys ? IncludeDirs().Concat(SystemIncludeDirs()) : IncludeDirs().Concat(SystemIncludeDirs()));
            if (p != null) { OpenFile(p, false); SetStatus("已打开 " + p); }
            else SetStatus($"找不到头文件 {m.Groups[2].Value}", "Msg.Warning");
            return;
        }
        IndexIncludes(tab);
        SourceLocation? loc;
        try { loc = _engine.FindDefinition(tab.EnginePath, text, offset, declaration); }
        catch { loc = null; }
        if (loc == null || string.IsNullOrEmpty(loc.File))
        {
            SetStatus("没有找到符号的定义", "Msg.Warning");
            return;
        }
        var target = string.Equals(loc.File, tab.EnginePath, StringComparison.OrdinalIgnoreCase) ? tab : File.Exists(loc.File) ? OpenFile(loc.File, false) : null;
        if (target == null) { SetStatus("定义所在文件不存在：" + loc.File, "Msg.Warning"); return; }
        if (target != tab) DocTabs.SelectedItem = target.Tab;
        target.GoTo(loc.Line, loc.Column);
        SetStatus($"{(declaration ? "声明" : "定义")}：{Path.GetFileName(loc.File)} 第 {loc.Line} 行");
    }

    void OnEditorCommand(EditorTab tab, string cmd, int line)
    {
        switch (cmd)
        {
            case "gotoDef": NavigateToDefinition(tab, tab.Editor.CaretOffset, false); break;
            case "gotoDecl": NavigateToDefinition(tab, tab.Editor.CaretOffset, true); break;
            case "rename": RenameSymbol(); break;
            case "format": _ = FormatCurrentAsync(); break;
            case "breakpoint": tab.ToggleBreakpoint(line); break;
            case "bookmark": tab.ToggleBookmark(line); break;
            case "bpcondition":
                if (tab.FilePath == null) { SetStatus("请先保存文件再设置条件断点", "Msg.Warning"); break; }
                EditBreakpointCondition(tab.FilePath, line);
                break;
            case "watch":
                var expr = tab.Editor.SelectedText.Length > 0 ? tab.Editor.SelectedText : tab.ExpressionAt(tab.Editor.CaretOffset);
                if (expr.Length > 0) { AddWatch(expr); ShowBottom(DebugTab); VarTabs.SelectedItem = WatchTab; }
                break;
        }
    }

    // ================= 重命名 =================

    void RenameSymbol()
    {
        var tab = Current;
        if (tab == null) return;
        var text = tab.Editor.Document.Text;
        List<Token> targets;
        string word;
        try { targets = _engine.RenameTargets(tab.EnginePath, text, tab.Editor.CaretOffset, out word); }
        catch { targets = new(); word = ""; }
        if (word.Length == 0 || targets.Count == 0) { SetStatus("光标处没有可重命名的符号", "Msg.Warning"); return; }
        if (CppWords.Keywords.Contains(word)) { SetStatus("不能重命名关键字", "Msg.Warning"); return; }
        var name = InputDialog.Ask(this, "重命名符号", $"将当前文件中的「{word}」（{targets.Count} 处）重命名为：", word);
        if (name == null) return;
        name = name.Trim();
        if (!Regex.IsMatch(name, @"^[A-Za-z_\p{L}][A-Za-z0-9_\p{L}]*$") || CppWords.Keywords.Contains(name))
        {
            MessageBox.Show(this, "新名称不是合法的 C/C++ 标识符。", "重命名符号", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (name == word) return;
        tab.ApplyRename(targets, name);
        SetStatus($"已重命名 {targets.Count} 处：{word} → {name}（仅当前文件，可 Ctrl+Z 撤销）");
    }

    // ================= 格式化 =================

    async Task FormatCurrentAsync()
    {
        var tab = Current;
        if (tab == null) return;
        var text = tab.Editor.Document.Text;
        var (tool, isAStyle) = CompilerService.FindFormatter(_settings, ActiveSet);
        string? result = null;
        string by = "内置格式化器";
        if (tool != null)
        {
            SetStatus($"正在使用 {Path.GetFileName(tool)} 格式化…", "Msg.Note");
            result = await CompilerService.RunFormatterAsync(tool, isAStyle, _settings.FormatStyle, _settings.TabSize, _settings.UseSpaces, text);
            if (result != null) by = Path.GetFileNameWithoutExtension(tool);
            else Log($"外部格式化工具 {tool} 运行失败，改用内置格式化器。");
        }
        result ??= CodeFormatter.Format(text, new FormatOptions
        {
            IndentUnit = _settings.UseSpaces ? new string(' ', Math.Max(1, _settings.TabSize)) : "\t",
            PadOperators = _settings.FormatPadOperators,
        });
        if (text.Contains("\r\n") && !result.Contains("\r\n")) result = result.Replace("\n", "\r\n");
        if (result == text) { SetStatus($"代码已是规范格式（{by}）"); return; }
        tab.ReplaceAllText(result);
        SetStatus($"已格式化（{by}），可 Ctrl+Z 撤销");
    }

    // ================= 结构（类浏览器）=================

    void RefreshOutline()
    {
        if (SideTabs.SelectedItem != OutlineTab) return;
        var filter = OutlineFilter.Text.Trim();
        var roots = new List<SymbolNode>();
        if (OutlineScope.SelectedIndex == 1)
        {
            foreach (var fi in _engine.Index.Files.Where(f => File.Exists(f.Path) || _tabs.Any(t => t.EnginePath == f.Path)).OrderBy(f => Path.GetFileName(f.Path)))
            {
                var fileNode = new SymbolNode { Name = Path.GetFileName(fi.Path), Glyph = "\uE943", BrushKey = "Msg.Note", File = fi.Path, Line = 1, Tip = fi.Path, IsExpanded = filter.Length > 0 };
                foreach (var n in BuildSymbolNodes(fi.Symbols, filter)) fileNode.Children.Add(n);
                if (fileNode.Children.Count > 0) roots.Add(fileNode);
            }
        }
        else if (Current?.LastIndex is { } fi)
        {
            roots.AddRange(BuildSymbolNodes(fi.Symbols, filter));
        }
        OutlineTree.ItemsSource = roots;
    }

    static IEnumerable<SymbolNode> BuildSymbolNodes(IEnumerable<Symbol> symbols, string filter)
    {
        foreach (var s in symbols.OrderBy(s => s.Line))
        {
            if (s.Kind is SymKind.Local or SymKind.Parameter || s.Name.Length == 0 || s.Name.StartsWith('<')) continue;
            var node = SymbolNode.FromSymbol(s);
            if (s.Kind is SymKind.Namespace or SymKind.Class or SymKind.Struct or SymKind.Union or SymKind.Enum)
                foreach (var c in BuildSymbolNodes(s.Children, filter)) node.Children.Add(c);
            bool match = filter.Length == 0 || s.Name.Contains(filter, StringComparison.OrdinalIgnoreCase);
            if (match || node.Children.Count > 0) yield return node;
        }
    }

    void OutlineScope_Changed(object sender, SelectionChangedEventArgs e) { if (IsLoaded) RefreshOutline(); }
    void OutlineFilter_Changed(object sender, TextChangedEventArgs e) => RefreshOutline();

    void GoToSymbolNode()
    {
        if (OutlineTree.SelectedItem is not SymbolNode n || string.IsNullOrEmpty(n.File)) return;
        var tab = _tabs.FirstOrDefault(t => string.Equals(t.EnginePath, n.File, StringComparison.OrdinalIgnoreCase)) ?? (File.Exists(n.File) ? OpenFile(n.File, false) : null);
        if (tab == null) return;
        DocTabs.SelectedItem = tab.Tab;
        tab.GoTo(n.Line);
    }

    void OutlineTree_DoubleClick(object sender, MouseButtonEventArgs e) { GoToSymbolNode(); e.Handled = true; }
    void OutlineTree_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) GoToSymbolNode(); }

    // ================= 在文件中查找 =================

    void ShowFindInFiles()
    {
        var init = Current?.Editor.SelectedText is { Length: > 0 and < 200 } sel && !sel.Contains('\n') ? sel : (Current is { } t ? t.ExpressionAt(t.Editor.CaretOffset) : "");
        var dlg = new FindInFilesWindow(init, _project != null || _folder != null) { Owner = this };
        TitleBar.Hook(dlg, () => _settings.Theme != "Light");
        if (dlg.ShowDialog() != true) return;
        _ = RunFindInFilesAsync(dlg.Pattern, dlg.UseRegex, dlg.MatchCase, dlg.WholeWord, dlg.Scope, dlg.Masks);
    }

    async Task RunFindInFilesAsync(string pattern, bool regex, bool matchCase, bool wholeWord, int scope, string masks)
    {
        var re = FileSearch.Build(pattern, regex, matchCase, wholeWord);
        if (re == null) { MessageBox.Show(this, "查找内容为空或正则表达式无效。", "在文件中查找", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        var openTexts = _tabs.Where(t => t.FilePath != null).ToDictionary(t => t.FilePath!, t => t.Editor.Document.Text, StringComparer.OrdinalIgnoreCase);
        List<string> files = scope switch
        {
            0 => Current?.FilePath is { } f ? new() { f } : new(),
            1 => openTexts.Keys.ToList(),
            _ => _project != null ? _project.Files.Select(_project.FullPath).Where(File.Exists).ToList()
                 : _folder != null ? FileSearch.EnumerateFiles(_folder, masks).Take(5000).ToList() : openTexts.Keys.ToList(),
        };
        SearchSummary.Text = $"正在查找“{pattern}” …";
        ShowBottom(SearchTab);
        var hits = await Task.Run(() =>
        {
            var all = new List<SearchHit>();
            foreach (var f in files)
            {
                try
                {
                    string text = openTexts.TryGetValue(f, out var t) ? t : new FileInfo(f).Length < 5_000_000 ? EditorTab.ReadFile(f).Item1 : "";
                    all.AddRange(FileSearch.SearchText(f, text, re, 5000 - all.Count));
                    if (all.Count >= 5000) break;
                }
                catch { }
            }
            return all;
        });
        SearchList.ItemsSource = hits;
        int fileCount = hits.Select(h => h.File).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        SearchSummary.Text = $"“{pattern}”：在 {fileCount} 个文件中找到 {hits.Count} 处（共搜索 {files.Count} 个文件）" + (hits.Count >= 5000 ? "，结果过多已截断" : "");
        SearchTab.Header = hits.Count > 0 ? $"搜索结果 ({hits.Count})" : "搜索结果";
    }

    void OpenSearchHit()
    {
        if (SearchList.SelectedItem is not SearchHit h || !File.Exists(h.File)) return;
        var tab = OpenFile(h.File, false);
        if (tab == null) return;
        tab.GoTo(h.Line, h.Column);
        var line = tab.Editor.Document.GetLineByNumber(Math.Clamp(h.Line, 1, tab.Editor.Document.LineCount));
        int start = line.Offset + Math.Min(h.Column - 1, line.Length);
        tab.Editor.Select(start, Math.Min(h.Length, line.EndOffset - start));
    }

    void SearchList_DoubleClick(object sender, MouseButtonEventArgs e) => OpenSearchHit();
    void SearchList_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) OpenSearchHit(); }

    // ================= 书签 =================

    void ToggleBookmarkAtCaret()
    {
        var cur = Current;
        if (cur == null) return;
        if (cur.FilePath == null) { SetStatus("请先保存文件再设置书签", "Msg.Warning"); return; }
        cur.ToggleBookmark(cur.Editor.TextArea.Caret.Line);
    }

    void GotoBookmark(bool forward)
    {
        var cur = Current;
        if (cur != null && cur.GotoBookmark(forward)) return;
        var first = _marks.AllBookmarks().FirstOrDefault(b => File.Exists(b.File));
        if (first.File == null) { SetStatus("没有书签（Ctrl+F2 设置）", "Msg.Warning"); return; }
        OpenFile(first.File, false)?.GoTo(first.Line);
    }

    void RefreshBookmarkList()
    {
        var list = new List<BookmarkEntry>();
        foreach (var (file, line) in _marks.AllBookmarks())
        {
            string preview = "";
            var tab = _tabs.FirstOrDefault(t => string.Equals(t.FilePath, file, StringComparison.OrdinalIgnoreCase));
            try
            {
                if (tab != null && line <= tab.Editor.Document.LineCount) preview = tab.Editor.Document.GetText(tab.Editor.Document.GetLineByNumber(line)).Trim();
                else if (File.Exists(file)) preview = File.ReadLines(file).Skip(line - 1).FirstOrDefault()?.Trim() ?? "";
            }
            catch { }
            list.Add(new BookmarkEntry { File = file, Line = line, Preview = preview });
        }
        BookmarkList.ItemsSource = list;
        BookmarkTab.Header = list.Count > 0 ? $"书签 ({list.Count})" : "书签";
    }

    void OpenBookmark()
    {
        if (BookmarkList.SelectedItem is BookmarkEntry b && File.Exists(b.File)) OpenFile(b.File, false)?.GoTo(b.Line);
    }

    void BookmarkList_DoubleClick(object sender, MouseButtonEventArgs e) => OpenBookmark();
    void BookmarkList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OpenBookmark();
        else if (e.Key == Key.Delete && BookmarkList.SelectedItem is BookmarkEntry b)
        {
            var tab = _tabs.FirstOrDefault(t => string.Equals(t.FilePath, b.File, StringComparison.OrdinalIgnoreCase));
            if (tab != null) tab.ToggleBookmark(b.Line);
            else { _marks.Peek(b.File)?.Bookmarks.Remove(b.Line); _marks.Save(); }
            RefreshBookmarkList();
        }
    }

    // ================= TODO =================

    void RefreshTodo()
    {
        var items = new List<TodoItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in _tabs)
        {
            seen.Add(t.EnginePath);
            items.AddRange(FileSearch.Todos(t.FilePath ?? t.DisplayName, t.Editor.Document.Text));
        }
        foreach (var f in WorkspaceFiles().Take(500))
        {
            if (!seen.Add(f)) continue;
            try { items.AddRange(FileSearch.Todos(f, EditorTab.ReadFile(f).Item1)); } catch { }
        }
        TodoList.ItemsSource = items;
        TodoSummary.Text = items.Count > 0 ? $"TODO / FIXME 注释：{items.Count} 条" : "没有 TODO / FIXME 注释";
        TodoTab.Header = items.Count > 0 ? $"TODO ({items.Count})" : "TODO";
    }

    void RefreshTodo_Click(object sender, RoutedEventArgs e) => RefreshTodo();

    void TodoList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (TodoList.SelectedItem is not TodoItem t) return;
        var tab = _tabs.FirstOrDefault(x => string.Equals(x.FilePath ?? x.DisplayName, t.File, StringComparison.OrdinalIgnoreCase)) ?? (File.Exists(t.File) ? OpenFile(t.File, false) : null);
        if (tab == null) return;
        DocTabs.SelectedItem = tab.Tab;
        tab.GoTo(t.Line);
    }
}
