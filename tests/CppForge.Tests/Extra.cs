using System.Text;
using CppForge.Models;
using CppForge.Services;

namespace Tests;

public static partial class Extra
{
    public static void Run(Action<string, bool, string> check)
    {
        foreach (var m in typeof(Extra).GetMethods().Where(m => m.Name.StartsWith("Test")).OrderBy(m => m.Name))
        {
            Console.WriteLine($"== {m.Name[4..]} ==");
            m.Invoke(null, new object[] { check });
        }
    }

    public static void TestA_GccParser(Action<string, bool, string> check)
    {
        var p = GccParser.Parse(@"D:\work\a.cpp:12:5: error: 'x' was not declared in this scope");
        check("gcc 错误行", p != null && p.Kind == ProblemKind.Error && p.Line == 12 && p.Column == 5, p?.Message ?? "null");
        var w = GccParser.Parse("main.cpp:3:10: warning: unused variable 'y' [-Wunused-variable]");
        check("gcc 警告行", w != null && w.Kind == ProblemKind.Warning && w.Line == 3, "");
        var l = GccParser.Parse(@"C:\x\ld.exe: main.o:main.cpp:(.text+0x1a): undefined reference to `foo()'");
        check("链接错误", l != null && l.Kind == ProblemKind.Error, "");
        check("普通行不解析", GccParser.Parse("In function 'int main()':") == null, "");
    }

    public static void TestB_DepFile(Action<string, bool, string> check)
    {
        var d = "obj/debug/main.o: main.cpp D:/proj/util.h \\\n  include/my\\ lib.h \\\n C:/mingw/x.h\nD:/proj/util.h:\n";
        var deps = DepFile.Parse(d);
        check("依赖解析数量", deps.Count == 4, string.Join("|", deps));
        check("盘符路径不被当作冒号", deps.Contains("D:/proj/util.h"), string.Join("|", deps));
        check("转义空格", deps.Contains("include/my lib.h"), string.Join("|", deps));
        var d2 = "D:/proj/obj/main.o: D:/proj/main.cpp\n";
        var deps2 = DepFile.Parse(d2);
        check("目标含盘符", deps2.Count == 1 && deps2[0] == "D:/proj/main.cpp", string.Join("|", deps2));
        check("obj 命名", DepFile.ObjName(@"src\sub\a.cpp") == "src_sub_a.o" && DepFile.ObjName(@"..\x.cpp") == "up_x.o", DepFile.ObjName(@"src\sub\a.cpp"));

        // 增量判断
        var dir = Path.Combine(Path.GetTempPath(), "cf_dep_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var src = Path.Combine(dir, "a.cpp");
            var hdr = Path.Combine(dir, "a.h");
            var obj = Path.Combine(dir, "a.o");
            var dep = Path.Combine(dir, "a.d");
            var sig = Path.Combine(dir, "a.sig");
            File.WriteAllText(src, "#include \"a.h\"");
            File.WriteAllText(hdr, "");
            var old = DateTime.UtcNow.AddMinutes(-10);
            File.SetLastWriteTimeUtc(src, old);
            File.SetLastWriteTimeUtc(hdr, old);
            File.WriteAllText(obj, "o");
            File.WriteAllText(dep, "a.o: a.cpp a.h\n");
            File.WriteAllText(sig, "flags1");
            check("最新时不重编", !DepFile.NeedsRebuild(obj, src, dep, sig, "flags1", dir, out var r1), r1);
            check("选项变化需重编", DepFile.NeedsRebuild(obj, src, dep, sig, "flags2", dir, out _), "");
            File.SetLastWriteTimeUtc(hdr, DateTime.UtcNow.AddMinutes(5));
            check("头文件变化需重编", DepFile.NeedsRebuild(obj, src, dep, sig, "flags1", dir, out var r2) && r2.Contains("a.h"), r2);
            File.Delete(obj);
            check("缺少目标需重编", DepFile.NeedsRebuild(obj, src, dep, sig, "flags1", dir, out _), "");
        }
        finally { Directory.Delete(dir, true); }
    }

    static CppProject SampleProject(string dir)
    {
        var p = new CppProject { Name = "Demo App", FilePath = Path.Combine(dir, "demo.cfproj"), CompileFlags = "-DLOCAL", LinkFlags = "-lgdi32" };
        p.Files.AddRange(new[] { "main.cpp", "src/util.cpp", "lib/c_part.c", "include/util.h", "skip.cpp" });
        p.FileOptions["src/util.cpp"] = new SourceFileOptions { Flags = "-O3 -DFAST" };
        p.FileOptions["skip.cpp"] = new SourceFileOptions { Compile = false };
        return p;
    }

    public static void TestC_Flags(Action<string, bool, string> check)
    {
        var s = new CompilerSet { CppStandard = "c++20", OptimizeLevel = "-O2", StaticLink = true, IncludeDirs = @"D:\inc;E:\x y", ExtraCompileFlags = "-DX" };
        var rel = BuildFlags.Compile(s, false, false);
        var dbg = BuildFlags.Compile(s, true, false);
        check("Release 选项", rel.Contains("-std=c++20") && rel.Contains("-O2") && rel.Contains("-I\"E:\\x y\"") && rel.Contains("-DX"), rel);
        check("Debug 选项", dbg.Contains("-g3 -O0") && !dbg.Contains("-O2"), dbg);
        check("Release 静态链接", BuildFlags.Link(s, false).Contains("-static"), BuildFlags.Link(s, false));
        check("Debug 不静态链接", !BuildFlags.Link(s, true).Contains("-static") && BuildFlags.Link(s, true).Contains("-g"), BuildFlags.Link(s, true));
        var src = Path.Combine(Path.GetTempPath(), "hello.cpp");
        var e1 = BuildFlags.SingleExePath(src, false);
        var e2 = BuildFlags.SingleExePath(src, true);
        check("F10 运行的 Release exe 与 Debug 分离", e1 != e2 && e1.EndsWith("hello.exe") && e2.Contains(Path.Combine("CppForge", "debug")), e2);

        var p = SampleProject(Path.GetTempPath());
        p.CppStandard = "gnu++17";
        p.StaticLink = false;
        var eff = p.Effective(s);
        check("项目覆盖编译器配置", eff.CppStandard == "gnu++17" && !eff.StaticLink && s.StaticLink, "");
        check("排除的文件不参与编译", p.SourceFiles.Count() == 3, string.Join("|", p.SourceFiles));
        check("可执行文件按模式分目录", p.ExePath(true).Contains(Path.Combine("bin", "debug")) && p.ExePath(false).Contains(Path.Combine("bin", "release")), p.ExePath(true));
        check("参数拆分", ProjectFileGenerator.SplitArgs("-DA \"-IC:/a b\" -lm").SequenceEqual(new[] { "-DA", "-IC:/a b", "-lm" }), "");
    }

    public static void TestD_Generators(Action<string, bool, string> check)
    {
        var p = SampleProject(Path.Combine(Path.GetTempPath(), "proj"));
        var s = new CompilerSet { CppStandard = "c++17", CStandard = "c11", OptimizeLevel = "-O2", StaticLink = true };
        var mk = ProjectFileGenerator.Makefile(p, s);
        check("Makefile 包含目标", mk.Contains("BIN = $(BINDIR)/Demo\\ App.exe"), "");
        check("Makefile 每个源文件一条规则", mk.Contains("$(OBJDIR)/main.o: main.cpp") && mk.Contains("$(OBJDIR)/src_util.o: src/util.cpp") && mk.Contains("$(OBJDIR)/lib_c_part.o: lib/c_part.c"), "");
        check("Makefile C 文件用 gcc", mk.Contains("$(CC) -c \"lib/c_part.c\""), "");
        check("Makefile 文件级选项", mk.Contains("$(CXXFLAGS) -O3 -DFAST -MMD -MP"), "");
        check("Makefile 依赖包含", mk.Contains("-include $(OBJS:.o=.d)"), "");
        check("Makefile 排除文件", !mk.Contains("skip"), "");
        check("Makefile 调试模式", mk.Contains("ifeq ($(MODE),debug)") && mk.Contains("LINKMODE = -static"), "");
        check("Makefile 规则行以 Tab 开头", mk.Split('\n').Where(l => l.Contains("$(CXX) -c")).All(l => l.StartsWith('\t')), "");
        var cm = ProjectFileGenerator.CMakeLists(p, s);
        check("CMake 标准", cm.Contains("set(CMAKE_CXX_STANDARD 17)") && cm.Contains("set(CMAKE_C_STANDARD 11)"), "");
        check("CMake 源文件", cm.Contains("\"src/util.cpp\"") && !cm.Contains("skip.cpp") && !cm.Contains("util.h\""), "");
        check("CMake 输出名", cm.Contains("OUTPUT_NAME \"Demo App\"") && cm.Contains("add_executable(Demo_App"), "");
        check("CMake 文件级选项", cm.Contains("COMPILE_OPTIONS \"-O3;-DFAST\""), "");
        check("CMake 静态链接", cm.Contains("-static"), "");
    }

    public static void TestE_Formatter(Action<string, bool, string> check)
    {
        var src = "#include <cstdio>\nint main(){\nint a=1,b=2;\nif(a==b)\nprintf(\"x=%d,y\",a);\nelse{\nfor(int i=0;i<3;i++){\nswitch(i){\ncase 0:\na+=i;\nbreak;\ndefault:\nbreak;\n}\n}\n}\nvector<pair<int,int>> v;\n/* 注释\n   保持 */\nreturn 0;   \n}\n";
        var f = CodeFormatter.Format(src);
        var lines = f.Split('\n');
        string L(int i) => i < lines.Length ? lines[i] : "";
        check("函数体缩进", L(2) == "    int a = 1, b = 2;", L(2));
        check("if 关键字空格", L(3) == "    if (a == b)", L(3));
        check("单语句 if 额外缩进且字符串不变", L(4) == "        printf(\"x=%d,y\", a);", L(4));
        check("else 回到原缩进", L(5) == "    else {", L(5));
        check("for 分号空格", L(6) == "        for (int i = 0; i < 3; i++) {", L(6));
        check("case 标签", L(8) == "                case 0:", L(8));
        check("case 语句缩进", L(9) == "                    a += i;", L(9));
        check("default 标签", L(11) == "                default:", L(11));
        check("模板尖括号不加空格", L(16) == "    vector<pair<int, int>> v;", L(16));
        check("多行注释保持", L(18) == "   保持 */", L(18));
        check("行尾空白清除", L(19) == "    return 0;", L(19));
        check("函数头花括号空格", L(1) == "int main() {", L(1));
        var misc = CodeFormatter.Format("int main(){\ncin>>n;\ncout<<a[i]<<endl;\nif(p->next!=nullptr&&i<n)x=std::max<int>(a,b);\nset<int>s;map<string,int>m;\n}\n").Split('\n');
        check("流运算符空格", misc[1] == "    cin >> n;" && misc[2] == "    cout << a[i] << endl;", misc[1] + "|" + misc[2]);
        check("比较与箭头", misc[3] == "    if (p->next != nullptr && i < n) x = std::max<int>(a, b);", misc[3]);
        check("模板声明", misc[4] == "    set<int>s; map<string, int>m;", misc[4]);
        check("重复格式化结果不变", CodeFormatter.Format(f) == f, "");
        var cls = CodeFormatter.Format("class A {\npublic:\nint x;\nprivate:\nint y;\n};\nauto f=[=](int&&k){return k;};\nbool operator==(const A&o)const;\n");
        var cl = cls.Split('\n');
        check("访问说明符", cl[1] == "public:" && cl[2] == "    int x;", cls);
        check("lambda [=] 不加空格", cl[6].Contains("[=]"), cl[6]);
        check("operator== 不拆开", cl[7].Contains("operator==("), cl[7]);
    }

    public static void TestF_Search(Action<string, bool, string> check)
    {
        var text = "int value = 1;\n// TODO: 优化这里\nint valueX = value + 1; /* FIXME 边界 */\n";
        var re = FileSearch.Build("value", false, true, true)!;
        var hits = FileSearch.SearchText("a.cpp", text, re);
        check("全字匹配", hits.Count == 2 && hits[0].Line == 1 && hits[1].Line == 3 && hits[1].Column == 14, string.Join("|", hits.Select(h => $"{h.Line}:{h.Column}")));
        var re2 = FileSearch.Build("VALUE", false, false, false)!;
        check("忽略大小写", FileSearch.SearchText("a.cpp", text, re2).Count == 3, "");
        check("非法正则返回 null", FileSearch.Build("(", true, false, false) == null, "");
        var todos = FileSearch.Todos("a.cpp", text);
        check("TODO 扫描", todos.Count == 2 && todos[0].Tag == "TODO" && todos[0].Line == 2 && todos[0].Text == "优化这里" && todos[1].Tag == "FIXME", string.Join("|", todos));
    }

    public static void TestG_Marks(Action<string, bool, string> check)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "cf_marks_" + Guid.NewGuid().ToString("N")[..8] + ".json");
        var file = Path.Combine(Path.GetTempPath(), "cf_mark_src.cpp");
        File.WriteAllText(file, "int main(){}");
        try
        {
            MarkStore.OverridePath = tmp;
            var m = new MarkStore();
            m.For(file).Breakpoints.Add(new BreakpointMark { Line = 3, Condition = "i == 5" });
            m.For(file).Bookmarks.Add(7);
            m.Save();
            var back = MarkStore.Load();
            var bps = back.AllBreakpoints().ToList();
            check("断点持久化（含条件）", bps.Count == 1 && bps[0].Mark.Condition == "i == 5" && bps[0].Mark.Line == 3, "");
            check("书签持久化", back.AllBookmarks().Single().Line == 7, "");
            check("路径大小写不敏感", back.Peek(file.ToUpperInvariant()) != null || !OperatingSystem.IsWindows(), "");
        }
        finally
        {
            MarkStore.OverridePath = null;
            File.Delete(file);
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    public static void TestI_Rename(Action<string, bool, string> check)
    {
        var src = "struct P { int x; };\nint x = 3;\nint f(int x) { return x + 1; }\nint main() {\n    P p; p.x = x; // x\n    int y = f(x);\n    return y;\n}\n";
        var eng = new CppForge.CodeModel.CodeEngine();
        int paramOff = src.IndexOf("int x)") + 4;
        var t1 = eng.RenameTargets("r.cpp", src, paramOff, out var w1);
        check("参数重命名限于函数内", w1 == "x" && t1.Count == 2 && t1.All(t => t.Line == 3), string.Join(",", t1.Select(t => t.Line)));
        int globalOff = src.IndexOf("int x = 3") + 4;
        var t2 = eng.RenameTargets("r.cpp", src, globalOff, out _);
        check("全局变量重命名不含成员和参数", t2.Count == 3 && t2.Count(t => t.Line == 2) == 1 && t2.Count(t => t.Line == 5) == 1 && t2.Count(t => t.Line == 6) == 1, string.Join(",", t2.Select(t => t.Line)));
        int fieldOff = src.IndexOf("p.x") + 2;
        var t3 = eng.RenameTargets("r.cpp", src, fieldOff, out _);
        check("成员重命名", t3.Count == 2 && t3.Any(t => t.Line == 1) && t3.Any(t => t.Line == 5), string.Join(",", t3.Select(t => t.Line)));
    }

    public static void TestH_Settings(Action<string, bool, string> check)
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"CompilerSets\":[{\"Name\":\"MinGW GCC 发布版\"},{\"Name\":\"MinGW GCC 调试版\",\"DebugInfo\":true}]}")!;
        old.EnsureSets();
        check("旧配置名迁移为 Release / Debug", old.CompilerSets.Select(x => x.Name).SequenceEqual(new[] { "MinGW GCC Release", "MinGW GCC Debug" }), string.Join(",", old.CompilerSets.Select(x => x.Name)));
        check("项目中的旧配置名仍能找到", old.FindSet("MinGW GCC 调试版")?.Name == "MinGW GCC Debug", "");
        var fresh = new AppSettings(); fresh.EnsureSets();
        check("默认配置名", fresh.CompilerSets[0].Name == "MinGW GCC Release" && fresh.CompilerSets[1].Name == "MinGW GCC Debug", "");
        var json = "{\"CompilerDir\":\"D:\\\\mingw64\\\\bin\",\"CppStandard\":\"c++20\",\"StaticLink\":false,\"Theme\":\"Light\"}";
        var s = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json)!;
        s.EnsureSets();
        check("旧设置迁移到编译器配置", s.CompilerSets.Count == 2 && s.Set.BinDir == @"D:\mingw64\bin" && s.Set.CppStandard == "c++20" && !s.Set.StaticLink, s.Set.BinDir);
        check("默认调试配置", s.CompilerSets[1].DebugInfo, "");
        check("默认代码模板", s.Snippets.Any(x => x.Name == "fori"), "");
        var c = s.Clone();
        c.Set.Name = "改名";
        check("Clone 深拷贝", s.Set.Name != "改名", "");
    }
}
