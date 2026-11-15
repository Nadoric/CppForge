using CppForge.CodeModel;

int passed = 0, failed = 0;
void Check(string name, bool ok, string detail = "")
{
    if (ok) { passed++; Console.WriteLine($"  [通过] {name}"); }
    else { failed++; Console.WriteLine($"  [失败] {name} {detail}"); }
}

Console.WriteLine("== 代码解析 ==");
const string Src = """
#include <bits/stdc++.h>
#include "util.h"
#define MAXN 100005
#define SQR(x) ((x)*(x))
using namespace std;
typedef long long ll;
using vi = vector<int>;

struct Point {
    int x, y;
    double dist() const;
    Point operator+(const Point& o) const { return {x + o.x, y + o.y}; }
};

class Shape {
public:
    virtual double area() const = 0;
    string name;
protected:
    int id;
};

class Circle : public Shape {
public:
    Circle(double r) : radius(r), center{0, 0} {}
    double area() const override { return 3.14 * radius * radius; }
    Point center;
private:
    double radius;
};

namespace geo {
    int counter = 0;
    Point origin() { return {0, 0}; }
    enum Color { RED, GREEN = 2, BLUE };
}

struct Node { int val; Node* next; vector<Node*> kids; };

double Point::dist() const { return sqrt(x * x + y * y); }

int a[MAXN], n;
vector<Point> pts;
map<string, vector<int>> idx;

int add(int a, int b = 1) { return a + b; }

int main()
{
    ll total = 0;
    Point p{1, 2};
    Node* head = new Node();
    vector<int> v(10);
    auto q = p;
    for (auto &pt : pts) {
        total += pt.x;
    }
    unsigned long long big = 0;
    Circle c(2.0);
    // TODO: 读入数据
    p.
    return 0;
}
""";
var fi = CppParser.Parse("main.cpp", Src);
var all = fi.All().ToList();
Symbol? Find(string n, SymKind k) => all.FirstOrDefault(s => s.Name == n && s.Kind == k);
Check("宏 MAXN", Find("MAXN", SymKind.Macro)?.MacroValue == "100005");
Check("带参宏 SQR", Find("SQR", SymKind.Macro)?.Args == "(x)");
Check("include 列表", fi.Includes.Count == 2 && fi.Includes[1].Name == "util.h" && !fi.Includes[1].IsSystem);
Check("typedef ll", Find("ll", SymKind.Typedef)?.Type == "long long");
Check("using vi", Find("vi", SymKind.Typedef)?.Type == "vector<int>");
var point = Find("Point", SymKind.Struct);
Check("结构体 Point 成员", point != null && point.Children.Any(c => c.Name == "x") && point.Children.Any(c => c.Name == "y") && point.Children.Any(c => c.Name == "dist"));
Check("运算符重载", point!.Children.Any(c => c.Name == "operator+"));
var circle = Find("Circle", SymKind.Class);
Check("类继承", circle?.Bases.FirstOrDefault() == "Shape");
Check("构造函数(初始化列表)", circle!.Children.Any(c => c.Kind == SymKind.Constructor && c.BodyStart > 0));
Check("成员 radius", circle.Children.Any(c => c.Name == "radius" && c.Type == "double" && c.Access == "private"));
Check("命名空间函数", Find("origin", SymKind.Function)?.Parent?.Name == "geo");
Check("枚举值", Find("GREEN", SymKind.EnumValue)?.MacroValue == "2");
Check("类外定义 Point::dist", all.Any(s => s.Name == "dist" && s.Qualifier == "Point" && s.IsDefinition));
Check("全局数组", Find("a", SymKind.Variable)?.Type == "int[]");
Check("全局 n", Find("n", SymKind.Variable)?.Type == "int");
Check("全局 map", Find("idx", SymKind.Variable)?.Type == "map<string, vector<int>>");
var add = Find("add", SymKind.Function);
Check("函数参数", add?.Params.Count == 2 && add.Args == "(int a, int b = 1)", add?.Args ?? "null");
Check("main 函数体", Find("main", SymKind.Function)?.BodyStart > 0);
Check("TODO 注释", fi.Comments.Any(c => c.Text.Contains("TODO")));

Console.WriteLine("== 局部变量 ==");
var main = Find("main", SymKind.Function)!;
int caretPos = Src.IndexOf("p.\n", StringComparison.Ordinal) + 2;
var locals = LocalScanner.Scan(fi, main.BodyStart, caretPos);
string L(string n) => locals.LastOrDefault(l => l.Name == n)?.Type ?? "<无>";
Check("ll total", L("total") == "ll", L("total"));
Check("Point p", L("p") == "Point", L("p"));
Check("Node* head", L("head") == "Node*", L("head"));
Check("vector<int> v", L("v") == "vector<int>", L("v"));
Check("auto q", L("q") == "auto", L("q"));
Check("unsigned long long big", L("big") == "unsigned long long", L("big"));
Check("Circle c", L("c") == "Circle", L("c"));
Check("范围 for 变量离开作用域", !locals.Any(l => l.Name == "pt"));

Console.WriteLine("== 补全 ==");
var eng = new CodeEngine();
List<string> Comp(string code, string marker = "|")
{
    int pos = code.IndexOf(marker, StringComparison.Ordinal);
    var text = code.Remove(pos, marker.Length);
    return eng.Complete("t.cpp", text, pos, out _, out _).Select(e => e.Text).ToList();
}
string Body(string body) => Src.Replace("    p.\n", body + "\n");
var r1 = Comp(Body("    p.|"));
Check("结构体成员 p.", r1.Contains("x") && r1.Contains("dist") && !r1.Contains("radius"), string.Join(",", r1));
var r2 = Comp(Body("    head->|"));
Check("指针成员 head->", r2.Contains("val") && r2.Contains("next") && r2.Contains("kids"), string.Join(",", r2));
var r3 = Comp(Body("    head->next->|"));
Check("链式 head->next->", r3.Contains("val"), string.Join(",", r3));
var r4 = Comp(Body("    v.|"));
Check("vector 成员", r4.Contains("push_back") && r4.Contains("size"), string.Join(",", r4));
var r5 = Comp(Body("    pts[0].|"));
Check("vector<Point>[i].", r5.Contains("x") && r5.Contains("y"), string.Join(",", r5));
var r6 = Comp(Body("    c.|"));
Check("继承成员 c.name", r6.Contains("area") && r6.Contains("name") && r6.Contains("center"), string.Join(",", r6));
var r7 = Comp(Body("    c.center.|"));
Check("嵌套成员 c.center.", r7.Contains("x"), string.Join(",", r7));
var r8 = Comp(Body("    geo::|"));
Check("命名空间 geo::", r8.Contains("origin") && r8.Contains("counter") && r8.Contains("Color"), string.Join(",", r8));
var r9 = Comp(Body("    idx[\"a\"].|"));
Check("map<string,vector<int>>[k].", r9.Contains("push_back"), string.Join(",", r9));
var r10 = Comp(Body("    q.|"));
Check("auto 推导 q.", r10.Contains("x") && r10.Contains("dist"), string.Join(",", r10));
var r11 = Comp(Body("    head->kids[0]->|"));
Check("vector<Node*>[i]->", r11.Contains("val"), string.Join(",", r11));
var r12 = Comp(Body("    for (auto &pt : pts) { pt.| }"));
Check("范围 for 元素 pt.", r12.Contains("x"), string.Join(",", r12));
var r13 = Comp(Body("    std::|"));
Check("std::", r13.Contains("vector") && r13.Contains("sort"));
var r14 = Comp(Body("    to|"));
Check("全局前缀 to → total/to_string", r14.Contains("total") && r14.Contains("to_string"), string.Join(",", r14));
var r15 = Comp(Body("    geo::origin().|"));
Check("函数返回值 geo::origin().", r15.Contains("x"), string.Join(",", r15));
var r16 = Comp(Body("    auto it = idx.begin(); it->|"));
Check("迭代器 it->", r16.Contains("first") && r16.Contains("second"), string.Join(",", r16));
var r17 = Comp(Body("    pts.back().|"));
Check("pts.back().", r17.Contains("dist"), string.Join(",", r17));
var r18 = Comp(Body("    Point* pp = &p; pp->|"));
Check("取地址 auto/指针 pp->", r18.Contains("x"), string.Join(",", r18));
var r19 = Comp(Src.Replace("double Point::dist() const { return sqrt(x * x + y * y); }", "double Point::dist() const { return sqrt(x * x + |); }"));
Check("成员函数内可见成员", r19.Contains("x") && r19.Contains("y"), string.Join(",", r19.Take(20)));

Console.WriteLine("== 参数提示 ==");
SignatureHelp? Sig(string code)
{
    int pos = code.IndexOf('|');
    return eng.Signatures("t.cpp", code.Remove(pos, 1), pos);
}
var s1 = Sig(Body("    add(1, |"));
Check("add 参数提示", s1 != null && s1.Signatures[0].Contains("int add(int a, int b = 1)") && s1.ArgIndex == 1, s1 == null ? "null" : string.Join(";", s1.Signatures));
var s2 = Sig(Body("    v.push_back(|"));
Check("vector::push_back 提示", s2 != null && s2.Signatures[0].Contains("push_back(const int& value)"), s2 == null ? "null" : string.Join(";", s2.Signatures));
var s3 = Sig(Body("    printf(\"%d\", |"));
Check("printf 提示", s3 != null && s3.Signatures[0].StartsWith("int printf"));
var s4 = Sig(Body("    Circle cc(|"));
Check("构造函数提示", s4 != null && s4.Signatures.Any(x => x.Contains("Circle(double r)")), s4 == null ? "null" : string.Join(";", s4.Signatures));

Console.WriteLine("== 跳转 / 悬停 ==");
SourceLocation? Def(string code, bool decl = false)
{
    int pos = code.IndexOf('|');
    return eng.FindDefinition("t.cpp", code.Remove(pos, 1), pos, decl);
}
int LineOf(string text, string s) => text[..text.IndexOf(s, StringComparison.Ordinal)].Count(c => c == '\n') + 1;
var bodyAdd = Body("    int z = ad|d(1, 2);");
var d1 = Def(bodyAdd);
Check("跳到函数定义", d1 != null && d1.Line == LineOf(Src, "int add("), d1?.Line.ToString() ?? "null");
var bodyDist = Body("    p.di|st();");
var d2 = Def(bodyDist);
Check("成员函数跳到类外定义", d2 != null && d2.Line == LineOf(Src, "double Point::dist()"), d2?.Line.ToString() ?? "null");
var d3 = Def(bodyDist, decl: true);
Check("成员函数跳到声明", d3 != null && d3.Line == LineOf(Src, "double dist() const;"), d3?.Line.ToString() ?? "null");
var d4 = Def(Body("    to|tal += 1;"));
Check("局部变量定义", d4 != null && d4.Line == LineOf(Src, "ll total = 0;"), d4?.Line.ToString() ?? "null");
var hv = Body("    p.dist();");
int hp = hv.IndexOf("p.dist();", StringComparison.Ordinal) + 3;
var h1 = eng.Hover("t.cpp", hv, hp);
Check("悬停信息", h1 != null && h1.Contains("double Point::dist() const"), h1 ?? "null");
var hq = Body("    q.x = 1;");
var h2 = eng.Hover("t.cpp", hq, hq.IndexOf("q.x = 1;", StringComparison.Ordinal));
Check("悬停 auto 推导类型", h2 != null && h2.StartsWith("Point q"), h2 ?? "null");

Console.WriteLine("== 词法 ==");
Check("注释内判断", CppLexer.IsInCommentOrString("int a; // abc", 12) && !CppLexer.IsInCommentOrString("int a; // abc\nint b", 19));
Check("字符串内判断", CppLexer.IsInCommentOrString("s = \"ab", 6) && !CppLexer.IsInCommentOrString("s = \"ab\";", 8));
Check("数字分隔符", CppLexer.Tokenize("int x = 1'000'000;").Count == 5);
Check("原始字符串", CppLexer.Tokenize("auto s = R\"(a\"b)\";").Count(t => t.Kind == TokKind.String) == 1);

Tests.Extra.Run(Check);

Console.WriteLine();
Console.WriteLine($"通过 {passed}，失败 {failed}");
return failed == 0 ? 0 : 1;
