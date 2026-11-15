namespace CppForge.CodeModel;

public enum SymKind
{
    Namespace, Class, Struct, Union, Enum, EnumValue, Function, Method, Constructor, Destructor,
    Field, Variable, Parameter, Local, Typedef, Macro,
}

public sealed class Symbol
{
    public string Name { get; set; } = "";
    public SymKind Kind { get; set; }
    /// <summary>变量/字段的类型，或函数返回类型，或 typedef 的目标类型。</summary>
    public string Type { get; set; } = "";
    /// <summary>函数参数文本，形如 "(int a, int b)"；宏的参数。</summary>
    public string Args { get; set; } = "";
    public string Suffix { get; set; } = "";
    public string File { get; set; } = "";
    public int Line { get; set; }
    public int Offset { get; set; }
    public int EndLine { get; set; }
    public int BodyStart { get; set; } = -1;
    public int BodyEnd { get; set; } = -1;
    public bool IsDefinition { get; set; }
    public bool IsStatic { get; set; }
    public string Access { get; set; } = "";
    /// <summary>类外定义的限定名，例如 "A::B"（对应 A::B::f）。</summary>
    public string Qualifier { get; set; } = "";
    public string MacroValue { get; set; } = "";
    /// <summary>auto 变量的初始化表达式 / 范围 for 的被遍历表达式。</summary>
    public string InitExpr { get; set; } = "";
    public bool IsRangeFor { get; set; }
    public Symbol? Parent { get; set; }
    public List<Symbol> Children { get; } = new();
    public List<string> Bases { get; } = new();
    public List<Symbol> Params { get; } = new();

    public bool IsType => Kind is SymKind.Class or SymKind.Struct or SymKind.Union or SymKind.Enum or SymKind.Typedef;
    public bool IsClassLike => Kind is SymKind.Class or SymKind.Struct or SymKind.Union;
    public bool IsFunction => Kind is SymKind.Function or SymKind.Method or SymKind.Constructor or SymKind.Destructor;
    public bool IsVariable => Kind is SymKind.Variable or SymKind.Field or SymKind.Parameter or SymKind.Local;

    /// <summary>完整作用域名（A::B::name）。</summary>
    public string ScopeName
    {
        get
        {
            var parts = new List<string>();
            for (var p = Parent; p != null; p = p.Parent) if (p.Name.Length > 0) parts.Insert(0, p.Name);
            if (Qualifier.Length > 0) parts.Add(Qualifier);
            return string.Join("::", parts);
        }
    }

    public string FullName => ScopeName.Length > 0 ? ScopeName + "::" + Name : Name;

    /// <summary>类所在的名字（成员函数的类名）。</summary>
    public string OwnerClassName
    {
        get
        {
            if (Qualifier.Length > 0) { var q = Qualifier.Split("::"); return q[^1]; }
            return Parent is { IsClassLike: true } ? Parent.Name : "";
        }
    }

    public string KindText => Kind switch
    {
        SymKind.Namespace => "命名空间",
        SymKind.Class => "类",
        SymKind.Struct => "结构体",
        SymKind.Union => "联合体",
        SymKind.Enum => "枚举",
        SymKind.EnumValue => "枚举值",
        SymKind.Function => "函数",
        SymKind.Method => "成员函数",
        SymKind.Constructor => "构造函数",
        SymKind.Destructor => "析构函数",
        SymKind.Field => "成员变量",
        SymKind.Variable => "全局变量",
        SymKind.Parameter => "参数",
        SymKind.Local => "局部变量",
        SymKind.Typedef => "类型别名",
        SymKind.Macro => "宏",
        _ => "",
    };

    /// <summary>用于提示的签名文本。</summary>
    public string Signature => Kind switch
    {
        SymKind.Function or SymKind.Method => $"{Type} {QualifiedDisplayName}{Args}{Suffix}".Trim(),
        SymKind.Constructor or SymKind.Destructor => $"{QualifiedDisplayName}{Args}",
        SymKind.Field or SymKind.Variable or SymKind.Parameter or SymKind.Local => $"{Type} {Name}".Trim(),
        SymKind.Typedef => $"typedef {Type} {Name}",
        SymKind.Macro => $"#define {Name}{Args} {MacroValue}".Trim(),
        SymKind.EnumValue => Parent != null ? $"{Parent.Name}::{Name}" + (MacroValue.Length > 0 ? " = " + MacroValue : "") : Name,
        SymKind.Class => "class " + FullName,
        SymKind.Struct => "struct " + FullName,
        SymKind.Union => "union " + FullName,
        SymKind.Enum => "enum " + FullName,
        SymKind.Namespace => "namespace " + FullName,
        _ => Name,
    };

    string QualifiedDisplayName => OwnerClassName.Length > 0 ? OwnerClassName + "::" + Name : Name;

    public override string ToString() => $"{Kind} {FullName}";

    public IEnumerable<Symbol> Descendants()
    {
        foreach (var c in Children)
        {
            yield return c;
            foreach (var d in c.Descendants()) yield return d;
        }
    }
}

public sealed record IncludeInfo(string Name, bool IsSystem, int Line);

/// <summary>一个文件的解析结果。</summary>
public sealed class FileIndex
{
    public string Path { get; init; } = "";
    public string Text { get; init; } = "";
    public List<Token> Tokens { get; init; } = new();
    public List<Symbol> Symbols { get; } = new();
    public List<IncludeInfo> Includes { get; } = new();
    public List<CommentInfo> Comments { get; } = new();
    public int Version { get; set; }

    public IEnumerable<Symbol> All()
    {
        foreach (var s in Symbols)
        {
            yield return s;
            foreach (var d in s.Descendants()) yield return d;
        }
    }

    /// <summary>包含 offset 的最内层函数定义。</summary>
    public Symbol? FunctionAt(int offset) =>
        All().Where(s => s.IsFunction && s.BodyStart >= 0 && s.BodyStart <= offset && offset <= s.BodyEnd)
             .OrderByDescending(s => s.BodyStart).FirstOrDefault();

    /// <summary>包含 offset 的最内层类定义。</summary>
    public Symbol? ClassAt(int offset) =>
        All().Where(s => s.IsClassLike && s.BodyStart >= 0 && s.BodyStart <= offset && offset <= s.BodyEnd)
             .OrderByDescending(s => s.BodyStart).FirstOrDefault();
}
