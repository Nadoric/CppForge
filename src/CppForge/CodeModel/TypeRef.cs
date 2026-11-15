using System.Text;

namespace CppForge.CodeModel;

/// <summary>简化的类型表示：名字 + 模板参数 + 指针/数组层数。</summary>
public sealed class TypeRef
{
    public string Name { get; set; } = "";
    public List<TypeRef> Args { get; } = new();
    public int Pointer { get; set; }
    public int Array { get; set; }

    static readonly HashSet<string> Drop = new() { "const", "volatile", "struct", "class", "union", "enum", "typename", "static", "inline", "constexpr", "mutable", "extern", "register", "thread_local" };

    public static TypeRef? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var toks = CppLexer.Tokenize(text);
        int i = 0;
        var t = ParseAt(toks, ref i);
        return t == null || t.Name.Length == 0 ? null : t;
    }

    static TypeRef? ParseAt(List<Token> toks, ref int i)
    {
        var r = new TypeRef();
        var name = new StringBuilder();
        bool lastWasBuiltin = false;
        while (i < toks.Count)
        {
            var t = toks[i];
            if (t.Kind == TokKind.Ident)
            {
                if (Drop.Contains(t.Text)) { i++; continue; }
                bool builtin = CppParser.BuiltinTypes.Contains(t.Text);
                if (name.Length > 0 && !(builtin && lastWasBuiltin)) break;
                if (name.Length > 0) name.Append(' ');
                name.Append(t.Text);
                lastWasBuiltin = builtin;
                i++;
                if (i < toks.Count && toks[i].Is("::"))
                {
                    // 只保留最后一段（std::vector -> vector）
                    name.Clear();
                    lastWasBuiltin = false;
                    i++;
                    continue;
                }
                if (i < toks.Count && toks[i].Is("<"))
                {
                    i++;
                    while (i < toks.Count && !toks[i].Is(">"))
                    {
                        if (toks[i].Is(",")) { i++; continue; }
                        if (toks[i].Kind == TokKind.Number) { r.Args.Add(new TypeRef { Name = toks[i].Text }); i++; continue; }
                        int before = i;
                        var a = ParseAt(toks, ref i);
                        if (a != null) r.Args.Add(a);
                        if (i == before) i++;
                    }
                    i++; // >
                    if (i < toks.Count && toks[i].Is("::"))
                    {
                        // vector<int>::iterator
                        i++;
                        if (i < toks.Count && toks[i].Kind == TokKind.Ident && toks[i].Text is "iterator" or "const_iterator" or "reverse_iterator")
                        {
                            var inner = new TypeRef { Name = name.ToString() };
                            inner.Args.AddRange(r.Args);
                            r.Args.Clear();
                            r.Args.Add(ElementOfContainer(inner) ?? new TypeRef { Name = "?" });
                            name.Clear().Append("__iter");
                            i++;
                        }
                        else { name.Clear(); r.Args.Clear(); continue; }
                    }
                    break;
                }
                continue;
            }
            if (t.Is("::")) { i++; continue; }
            break;
        }
        r.Name = name.ToString();
        while (i < toks.Count)
        {
            var t = toks[i];
            if (t.Is("*")) { r.Pointer++; i++; }
            else if (t.Is("&") || t.Is("&&") || (t.Kind == TokKind.Ident && Drop.Contains(t.Text))) i++;
            else if (t.Is("["))
            {
                r.Array++;
                while (i < toks.Count && !toks[i].Is("]")) i++;
                i++;
            }
            else break;
        }
        return r;
    }

    public TypeRef Clone()
    {
        var c = new TypeRef { Name = Name, Pointer = Pointer, Array = Array };
        c.Args.AddRange(Args);
        return c;
    }

    public TypeRef? Deref()
    {
        if (Pointer > 0) { var c = Clone(); c.Pointer--; return c; }
        if (Array > 0) { var c = Clone(); c.Array--; return c; }
        return null;
    }

    public bool IsIndirect => Pointer > 0 || Array > 0;

    /// <summary>容器元素类型（不考虑指针）。</summary>
    public static TypeRef? ElementOfContainer(TypeRef t)
    {
        switch (t.Name)
        {
            case "vector" or "deque" or "array" or "list" or "set" or "multiset" or "unordered_set" or "forward_list" or "valarray" or "initializer_list":
                return t.Args.Count > 0 ? t.Args[0] : null;
            case "string" or "basic_string" or "string_view":
                return new TypeRef { Name = "char" };
            case "wstring":
                return new TypeRef { Name = "wchar_t" };
            case "map" or "unordered_map" or "multimap":
                if (t.Args.Count < 2) return null;
                var p = new TypeRef { Name = "pair" };
                p.Args.Add(t.Args[0]);
                p.Args.Add(t.Args[1]);
                return p;
            case "__iter":
                return t.Args.Count > 0 ? t.Args[0] : null;
        }
        return null;
    }

    public override string ToString()
    {
        var sb = new StringBuilder(Name);
        if (Args.Count > 0) sb.Append('<').Append(string.Join(", ", Args)).Append('>');
        sb.Append('*', Pointer);
        for (int k = 0; k < Array; k++) sb.Append("[]");
        return sb.ToString();
    }
}
