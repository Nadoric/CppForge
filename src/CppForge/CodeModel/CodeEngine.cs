using System.IO;

namespace CppForge.CodeModel;

public enum EntryKind { Keyword, Snippet, Function, Method, Variable, Field, Local, Class, Enum, EnumValue, Macro, Namespace, Type }

public sealed record CompletionEntry(string Text, EntryKind Kind, string Description, string? Insert = null);

public sealed record SourceLocation(string File, int Line, int Column = 1);

public sealed class SignatureHelp
{
    public List<string> Signatures { get; } = new();
    public int ArgIndex { get; set; }
    public int ParenOffset { get; set; }
}

/// <summary>代码智能引擎：补全、参数提示、跳转定义、悬停信息。</summary>
public sealed class CodeEngine
{
    public ProjectIndex Index { get; } = new();

    string? _lastText;
    FileIndex? _lastFile;

    /// <summary>解析（带缓存）并把结果放入索引。</summary>
    public FileIndex ParseCurrent(string path, string text)
    {
        if (ReferenceEquals(text, _lastText) && _lastFile != null && _lastFile.Path == path) return _lastFile;
        var fi = CppParser.Parse(path, text);
        _lastText = text;
        _lastFile = fi;
        Index.Update(fi);
        return fi;
    }

    // ===================== 上下文 =====================

    sealed class Ctx
    {
        public FileIndex File = null!;
        public int Offset;
        public Symbol? Func;
        public Symbol? Cls;
        public List<Symbol> Locals = new();
        public int Depth;
    }

    Ctx MakeContext(FileIndex fi, int offset)
    {
        var ctx = new Ctx { File = fi, Offset = offset };
        ctx.Func = fi.FunctionAt(offset);
        if (ctx.Func != null)
        {
            ctx.Locals.AddRange(ctx.Func.Params);
            ctx.Locals.AddRange(LocalScanner.Scan(fi, ctx.Func.BodyStart, offset));
            var owner = ctx.Func.OwnerClassName;
            if (owner.Length > 0) ctx.Cls = FindClass(owner);
        }
        ctx.Cls ??= fi.ClassAt(offset);
        return ctx;
    }

    // ===================== 符号查找 =====================

    public Symbol? FindTypeSymbol(string name)
    {
        var list = Index.ByName(name).Where(s => s.IsType).ToList();
        return list.FirstOrDefault(s => s.IsClassLike && s.Children.Count > 0) ?? list.FirstOrDefault(s => s.IsClassLike || s.Kind == SymKind.Enum) ?? list.FirstOrDefault();
    }

    public Symbol? FindClass(string name)
    {
        var s = FindTypeSymbol(name);
        for (int i = 0; i < 5 && s is { Kind: SymKind.Typedef }; i++)
        {
            var t = TypeRef.Parse(s.Type);
            if (t == null) return null;
            s = FindTypeSymbol(t.Name);
        }
        return s is { IsClassLike: true } or { Kind: SymKind.Enum } ? s : null;
    }

    Symbol? LookupVariable(Ctx ctx, string name)
    {
        var local = ctx.Locals.LastOrDefault(l => l.Name == name);
        if (local != null) return local;
        if (ctx.Cls != null)
        {
            var m = MemberSymbols(ctx.Cls, new HashSet<Symbol>()).FirstOrDefault(s => s.Name == name && (s.IsVariable || s.Kind == SymKind.EnumValue));
            if (m != null) return m;
        }
        var g = Index.ByName(name).FirstOrDefault(s => (s.Kind == SymKind.Variable && (s.Parent == null || s.Parent.Kind == SymKind.Namespace)) || s.Kind == SymKind.EnumValue);
        if (g != null) return g;
        if (Stl.Objects.TryGetValue(name, out var objType))
            return new Symbol { Name = name, Kind = SymKind.Variable, Type = objType, File = "" };
        return null;
    }

    /// <summary>类的所有成员（含基类）。</summary>
    IEnumerable<Symbol> MemberSymbols(Symbol cls, HashSet<Symbol> seen)
    {
        if (!seen.Add(cls)) yield break;
        foreach (var c in cls.Children)
        {
            yield return c;
            if (c.Kind == SymKind.Enum && !c.Name.StartsWith("<")) foreach (var ev in c.Children) yield return ev;
            if (c.Kind == SymKind.Enum && c.Name.StartsWith("<")) foreach (var ev in c.Children) yield return ev;
        }
        foreach (var b in cls.Bases)
        {
            var bt = TypeRef.Parse(b);
            var bc = bt != null ? FindClass(bt.Name) : null;
            if (bc != null) foreach (var m in MemberSymbols(bc, seen)) yield return m;
        }
    }

    TypeRef? TypeOfSymbol(Symbol s, Ctx ctx)
    {
        if (ctx.Depth++ > 24) return null;
        try
        {
            if (s.Kind == SymKind.EnumValue) return new TypeRef { Name = s.Type };
            if (s.IsFunction) return TypeRef.Parse(s.Type);
            if (s.IsRangeFor)
            {
                var ct = TypeOfExpr(s.InitExpr, ctx);
                if (ct == null) return null;
                return ct.Array > 0 || ct.Pointer > 0 ? ct.Deref() : ElementType(ct);
            }
            var tt = s.Type.Replace("const", "").Replace("&", "").Trim();
            if (tt == "auto" || tt == "auto*")
            {
                if (s.InitExpr.Length == 0) return null;
                var r = TypeOfExpr(s.InitExpr, ctx);
                if (r != null && tt == "auto*" && r.Pointer == 0) r.Pointer = 1;
                return r;
            }
            return TypeRef.Parse(s.Type);
        }
        finally { ctx.Depth--; }
    }

    TypeRef? TypeOfExpr(string expr, Ctx ctx)
    {
        var toks = CppLexer.Tokenize(expr);
        if (toks.Count == 0) return null;
        var f = toks[0];
        if (f.Is("new"))
        {
            var typeText = CppParser.Join(toks.Skip(1).TakeWhile(t => !t.Is("(") && !t.Is("[") && !t.Is("{")));
            var t = TypeRef.Parse(typeText);
            if (t != null) t.Pointer++;
            return t;
        }
        if (toks.Count == 1)
        {
            switch (f.Kind)
            {
                case TokKind.Number:
                    var n = f.Text.ToLowerInvariant();
                    if (!n.StartsWith("0x") && (n.Contains('.') || n.Contains('e'))) return new TypeRef { Name = n.EndsWith('f') ? "float" : "double" };
                    return new TypeRef { Name = n.EndsWith("ll") ? "long long" : "int" };
                case TokKind.String: return new TypeRef { Name = "char", Pointer = 1 };
                case TokKind.Char: return new TypeRef { Name = "char" };
            }
            if (f.Text is "true" or "false") return new TypeRef { Name = "bool" };
        }
        if (f.Kind == TokKind.Ident && f.Text is "static_cast" or "dynamic_cast" or "reinterpret_cast" or "const_cast" && toks.Count > 2 && toks[1].Is("<"))
        {
            int close = toks.FindIndex(2, t => t.Is(">"));
            if (close > 0) return TypeRef.Parse(CppParser.Join(toks.Skip(2).Take(close - 2)));
        }
        // 构造表达式 vector<int>(n) / Point{1, 2}
        if (f.Kind == TokKind.Ident && (Stl.Types.ContainsKey(f.Text) || FindTypeSymbol(f.Text) != null) && toks.Count > 1 && (toks[1].Is("<") || toks[1].Is("(") || toks[1].Is("{")))
        {
            int stop = toks.FindIndex(t => t.Is("(") || t.Is("{"));
            if (stop > 0) return TypeRef.Parse(CppParser.Join(toks.Take(stop)));
        }
        // &x -> 指针
        bool addr = f.Is("&");
        bool deref = f.Is("*");
        var chain = ExtractChain(toks, toks.Count - 1, out _);
        if (chain == null) return null;
        var r = ResolveChain(chain, ctx);
        if (r == null) return null;
        if (addr) { r = r.Clone(); r.Pointer++; }
        if (deref) r = r.IsIndirect ? r.Deref() : ElementType(r);
        return r;
    }

    // ===================== 表达式链 =====================

    public sealed class Seg
    {
        public string Op = "";
        public string Name = "";
        public bool IsCall;
        public int Index;
        public override string ToString() => $"{Op}{Name}{(IsCall ? "()" : "")}{string.Concat(Enumerable.Repeat("[]", Index))}";
    }

    /// <summary>从 end（含）向前提取 a.b->c[i].f() 形式的表达式链。</summary>
    public static List<Seg>? ExtractChain(List<Token> toks, int end, out int startIndex)
    {
        startIndex = end;
        var segs = new List<Seg>();
        int i = end;
        while (i >= 0)
        {
            int index = 0;
            while (i >= 0 && toks[i].Is("]"))
            {
                int j = MatchBack(toks, i, "[", "]");
                if (j < 0) return null;
                index++;
                i = j - 1;
            }
            if (i < 0) return null;
            var seg = new Seg { Index = index };
            if (toks[i].Is(")"))
            {
                int j = MatchBack(toks, i, "(", ")");
                if (j <= 0) return null;
                i = j - 1;
                // 模板调用 get<int>(...)
                if (toks[i].Is(">"))
                {
                    int k = MatchBack(toks, i, "<", ">");
                    if (k <= 0) return null;
                    i = k - 1;
                }
                if (toks[i].Kind != TokKind.Ident) return null;
                seg.IsCall = true;
            }
            if (toks[i].Kind != TokKind.Ident) return segs.Count == 0 ? null : Finish();
            seg.Name = toks[i].Text;
            segs.Add(seg);
            startIndex = i;
            i--;
            if (i >= 0 && (toks[i].Is(".") || toks[i].Is("->") || toks[i].Is("::")))
            {
                seg.Op = toks[i].Text;
                i--;
                if (seg.Op == "::" && (i < 0 || toks[i].Kind != TokKind.Ident && !toks[i].Is(">"))) break;
                // 跳过 vector<int>:: 这类模板作用域
                if (seg.Op == "::" && toks[i].Is(">"))
                {
                    int k = MatchBack(toks, i, "<", ">");
                    if (k <= 0) break;
                    i = k - 1;
                }
                continue;
            }
            break;
        }
        return Finish();

        List<Seg> Finish()
        {
            segs.Reverse();
            // Op 存的是“该段之前”的运算符：上面循环把运算符记在了后一段上，需要右移
            var ops = segs.Select(s => s.Op).ToList();
            for (int k = 0; k < segs.Count; k++) segs[k].Op = k == 0 ? (ops[0] == "::" ? "::" : "") : ops[k];
            return segs;
        }
    }

    static int MatchBack(List<Token> toks, int close, string o, string c)
    {
        int d = 0;
        for (int i = close; i >= 0; i--)
        {
            if (toks[i].Is(c)) d++;
            else if (toks[i].Is(o) && --d == 0) return i;
        }
        return -1;
    }

    TypeRef? ResolveChain(List<Seg> segs, Ctx ctx)
    {
        if (segs.Count == 0 || ctx.Depth > 24) return null;
        ctx.Depth++;
        try
        {
            TypeRef? t;
            int k = 0;
            var s0 = segs[0];
            if (s0.Name == "this") t = ctx.Cls != null ? new TypeRef { Name = ctx.Cls.Name, Pointer = 1 } : null;
            else if (segs.Count > 1 && segs[1].Op == "::")
            {
                // 作用域访问 A::member / std::xxx
                var scope = s0.Name;
                k = 1;
                while (k + 1 < segs.Count && segs[k + 1].Op == "::") { scope = segs[k].Name; k++; }
                var member = segs[k];
                t = null;
                var cls = FindClass(scope);
                if (cls != null)
                {
                    var m = MemberSymbols(cls, new HashSet<Symbol>()).FirstOrDefault(x => x.Name == member.Name);
                    if (m != null) t = m.IsType ? new TypeRef { Name = m.Name } : TypeOfSymbol(m, ctx);
                }
                else
                {
                    var g = Index.ByName(member.Name).FirstOrDefault(x => x.Parent?.Name == scope || x.Qualifier == scope);
                    if (g != null) t = g.IsType ? new TypeRef { Name = g.Name } : TypeOfSymbol(g, ctx);
                    else if (scope == "std" && Stl.Objects.TryGetValue(member.Name, out var ot)) t = new TypeRef { Name = ot };
                }
                t = ApplyIndex(t, member.Index);
                for (int j = k + 1; j < segs.Count && t != null; j++) t = Step(t, segs[j], ctx);
                return t;
            }
            else if (s0.IsCall)
            {
                var fn = Index.ByName(s0.Name).FirstOrDefault(x => x.IsFunction && x.Type.Length > 0);
                if (fn == null && ctx.Cls != null)
                    fn = MemberSymbols(ctx.Cls, new HashSet<Symbol>()).FirstOrDefault(x => x.IsFunction && x.Name == s0.Name);
                t = fn != null ? TypeRef.Parse(fn.Type) : null;
                if (t == null && (Stl.Types.ContainsKey(s0.Name) || FindTypeSymbol(s0.Name) != null)) t = new TypeRef { Name = s0.Name };
            }
            else
            {
                var v = LookupVariable(ctx, s0.Name);
                t = v != null ? TypeOfSymbol(v, ctx) : null;
            }
            t = ApplyIndex(t, s0.Index);
            for (int j = 1; j < segs.Count && t != null; j++) t = Step(t, segs[j], ctx);
            return t;
        }
        finally { ctx.Depth--; }
    }

    TypeRef? ApplyIndex(TypeRef? t, int count)
    {
        for (int i = 0; i < count && t != null; i++) t = t.IsIndirect ? t.Deref() : ElementType(t);
        return t;
    }

    TypeRef? Step(TypeRef t, Seg seg, Ctx ctx)
    {
        if (seg.Op == "->") t = ArrowTarget(t) ?? t;
        else if (seg.Op == "." && t.Pointer > 0) t = t.Deref()!; // 宽容处理：对指针用 . 也给出成员
        var r = MemberType(t, seg.Name, ctx);
        return ApplyIndex(r, seg.Index);
    }

    TypeRef? ArrowTarget(TypeRef t)
    {
        if (t.IsIndirect) return t.Deref();
        if (t.Name is "unique_ptr" or "shared_ptr" or "weak_ptr" or "optional" or "__iter" && t.Args.Count > 0) return t.Args[0];
        return null;
    }

    TypeRef? ElementType(TypeRef t)
    {
        var e = TypeRef.ElementOfContainer(t);
        if (e != null) return t.Name is "map" or "unordered_map" or "multimap" ? (t.Args.Count > 1 ? t.Args[1] : null) : e;
        if (t.Name == "bitset") return new TypeRef { Name = "bool" };
        var cls = FindClass(t.Name);
        var op = cls != null ? MemberSymbols(cls, new HashSet<Symbol>()).FirstOrDefault(m => m.Name == "operator[]") : null;
        return op != null ? TypeRef.Parse(op.Type) : null;
    }

    TypeRef? MemberType(TypeRef t, string name, Ctx ctx)
    {
        if (Stl.Types.TryGetValue(t.Name, out var members))
        {
            var m = members.FirstOrDefault(x => x.Name == name);
            return m == null ? null : TypeRef.Parse(Substitute(m.Ret, t));
        }
        var cls = ResolveClassOf(t);
        if (cls == null) return null;
        var sym = MemberSymbols(cls, new HashSet<Symbol>()).FirstOrDefault(x => x.Name == name);
        return sym == null ? null : sym.IsType ? new TypeRef { Name = sym.Name } : TypeOfSymbol(sym, ctx);
    }

    Symbol? ResolveClassOf(TypeRef t) => FindClass(t.Name);

    /// <summary>把 STL 返回类型里的占位符替换成实际类型。</summary>
    public static string Substitute(string ret, TypeRef owner)
    {
        string A(int i) => owner.Args.Count > i ? owner.Args[i].ToString() : "?";
        string vt = owner.Name is "string" or "basic_string" ? "char" : Stl.IsMap(owner.Name) ? $"pair<{A(0)}, {A(1)}>" : A(0);
        var toks = CppLexer.Tokenize(ret);
        var parts = toks.Select(tk => tk.Kind != TokKind.Ident ? tk.Text : tk.Text switch
        {
            "T" or "K" => owner.Name is "string" ? "char" : A(0),
            "U" or "V" => A(1),
            "VT" => vt,
            "IT" => $"__iter<{vt}>",
            "self" => owner.ToString(),
            _ => tk.Text,
        });
        var sb = new System.Text.StringBuilder();
        foreach (var part in parts)
        {
            if (part.Length == 0) continue;
            if (sb.Length > 0)
            {
                char last = sb[^1];
                bool identStart = CppLexer.IsIdentChar(part[0]);
                if ((CppLexer.IsIdentChar(last) && identStart) || last == ',' || ((last == '&' || last == '*') && identStart) || part == "=" || last == '=') sb.Append(' ');
            }
            sb.Append(part);
        }
        return sb.ToString();
    }

    // ===================== 补全 =====================

    public List<CompletionEntry> Complete(string path, string text, int caret, out int start, out bool memberContext)
    {
        memberContext = false;
        start = caret;
        while (start > 0 && CppLexer.IsIdentChar(text[start - 1])) start--;
        var prefix = text[start..caret];
        var fi = ParseCurrent(path, text);
        var toks = fi.Tokens;
        int st = start;
        int ti = toks.FindLastIndex(t => t.End <= st);
        var result = new List<CompletionEntry>();
        var ctx = MakeContext(fi, caret);
        if (ti >= 0 && toks[ti].End <= start && (toks[ti].Is(".") || toks[ti].Is("->") || toks[ti].Is("::")))
        {
            memberContext = true;
            var op = toks[ti].Text;
            var chain = ExtractChain(toks, ti - 1, out _);
            if (op == "::")
            {
                var scopeName = chain is { Count: > 0 } ? chain[^1].Name : "";
                AddScopeMembers(scopeName, result);
            }
            else if (chain != null)
            {
                var t = ResolveChain(chain, ctx);
                if (t != null)
                {
                    if (op == "->") t = ArrowTarget(t) ?? t;
                    else if (t.Pointer > 0) t = t.Deref()!;
                    AddTypeMembers(t, result);
                }
            }
            return Filter(result, prefix);
        }
        // 普通标识符
        foreach (var l in ctx.Locals.GroupBy(x => x.Name).Select(g => g.Last()))
            result.Add(new CompletionEntry(l.Name, EntryKind.Local, l.Signature));
        if (ctx.Cls != null)
            foreach (var m in MemberSymbols(ctx.Cls, new HashSet<Symbol>()))
                if (m.Kind is not (SymKind.Constructor or SymKind.Destructor)) result.Add(Entry(m));
        foreach (var s in Index.GlobalSymbols())
        {
            if (s.Kind is SymKind.Method or SymKind.Constructor or SymKind.Destructor && s.Qualifier.Length > 0) continue;
            if (s.Name.StartsWith('<') || s.Name.StartsWith("operator")) continue;
            result.Add(Entry(s));
        }
        foreach (var (name, sig) in Stl.Functions) result.Add(new CompletionEntry(name, EntryKind.Function, sig));
        foreach (var n in Stl.StdNames) result.Add(new CompletionEntry(n, Stl.Types.ContainsKey(n) ? EntryKind.Class : EntryKind.Variable, "std::" + n));
        return Filter(result, prefix);
    }

    static List<CompletionEntry> Filter(List<CompletionEntry> list, string prefix)
    {
        var seen = new HashSet<string>();
        var r = new List<CompletionEntry>();
        foreach (var e in list)
        {
            if (prefix.Length > 0 && !e.Text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (e.Text == prefix) continue;
            if (seen.Add(e.Text)) r.Add(e);
        }
        return r;
    }

    static CompletionEntry Entry(Symbol s) => new(s.Name, s.Kind switch
    {
        SymKind.Function => EntryKind.Function,
        SymKind.Method or SymKind.Constructor or SymKind.Destructor => EntryKind.Method,
        SymKind.Field => EntryKind.Field,
        SymKind.Variable => EntryKind.Variable,
        SymKind.Local or SymKind.Parameter => EntryKind.Local,
        SymKind.Class or SymKind.Struct or SymKind.Union => EntryKind.Class,
        SymKind.Enum => EntryKind.Enum,
        SymKind.EnumValue => EntryKind.EnumValue,
        SymKind.Macro => EntryKind.Macro,
        SymKind.Namespace => EntryKind.Namespace,
        _ => EntryKind.Type,
    }, s.Signature);

    void AddTypeMembers(TypeRef t, List<CompletionEntry> result)
    {
        if (Stl.Types.TryGetValue(t.Name, out var members))
        {
            foreach (var m in members)
                result.Add(new CompletionEntry(m.Name, m.IsField ? EntryKind.Field : EntryKind.Method, Substitute(m.IsField ? $"{m.Ret} {m.Name}" : $"{m.Ret} {m.Name}{m.Args}", t)));
            return;
        }
        var cls = ResolveClassOf(t);
        if (cls == null) return;
        foreach (var m in MemberSymbols(cls, new HashSet<Symbol>()))
        {
            if (m.Kind is SymKind.Constructor or SymKind.Destructor || m.Name.StartsWith("operator") || m.Name.StartsWith('<')) continue;
            result.Add(Entry(m));
        }
    }

    void AddScopeMembers(string scope, List<CompletionEntry> result)
    {
        if (scope == "std")
        {
            foreach (var n in Stl.StdNames) result.Add(new CompletionEntry(n, Stl.Types.ContainsKey(n) ? EntryKind.Class : EntryKind.Variable, "std::" + n));
            foreach (var (name, sig) in Stl.Functions) result.Add(new CompletionEntry(name, EntryKind.Function, sig));
            return;
        }
        if (scope is "ios" or "ios_base") { result.Add(new CompletionEntry("sync_with_stdio", EntryKind.Method, "bool sync_with_stdio(bool sync = true)")); return; }
        var cls = FindClass(scope);
        if (cls != null)
        {
            foreach (var m in MemberSymbols(cls, new HashSet<Symbol>()))
                if (!m.Name.StartsWith('<')) result.Add(Entry(m));
            return;
        }
        foreach (var ns in Index.ByName(scope).Where(s => s.Kind == SymKind.Namespace))
            foreach (var c in ns.Children) if (!c.Name.StartsWith('<')) result.Add(Entry(c));
    }

    // ===================== 参数提示 =====================

    public SignatureHelp? Signatures(string path, string text, int caret)
    {
        var fi = ParseCurrent(path, text);
        var toks = fi.Tokens;
        int ti = toks.FindLastIndex(t => t.End <= caret);
        int depth = 0, args = 0;
        for (int i = ti; i >= 0; i--)
        {
            var t = toks[i];
            if (t.Is(")") || t.Is("]") || t.Is("}")) { depth++; continue; }
            if (t.Is("[") || t.Is("{")) { if (depth == 0) return null; depth--; continue; }
            if (t.Is(";") && depth == 0) return null;
            if (t.Is(",") && depth == 0) { args++; continue; }
            if (t.Is("("))
            {
                if (depth > 0) { depth--; continue; }
                var help = new SignatureHelp { ArgIndex = args, ParenOffset = t.Offset };
                var chain = ExtractChain(toks, i - 1, out int chainStart);
                if (chain == null || chain.Count == 0) return null;
                var name = chain[^1].Name;
                var ctx = MakeContext(fi, caret);
                // 声明式构造：Circle c(…) / vector<int> v(…)
                if (chain.Count == 1 && chainStart > 0 && (toks[chainStart - 1].Kind == TokKind.Ident || toks[chainStart - 1].Is(">")) && !CppParser.StatementKeywords.Contains(toks[chainStart - 1].Text))
                {
                    int ti2 = chainStart - 1;
                    if (toks[ti2].Is(">")) { int k = MatchBack(toks, ti2, "<", ">"); ti2 = k - 1; }
                    if (ti2 >= 0 && toks[ti2].Kind == TokKind.Ident && FindClass(toks[ti2].Text) is { } ctorCls)
                    {
                        foreach (var c in ctorCls.Children.Where(c => c.Kind == SymKind.Constructor)) help.Signatures.Add(c.Signature);
                        if (help.Signatures.Count > 0) return help;
                    }
                }
                if (chain.Count > 1 && chain[^1].Op is "." or "->")
                {
                    var owner = ResolveChain(chain.Take(chain.Count - 1).ToList(), ctx);
                    if (owner != null)
                    {
                        if (chain[^1].Op == "->") owner = ArrowTarget(owner) ?? owner;
                        else if (owner.Pointer > 0) owner = owner.Deref()!;
                        if (Stl.Types.TryGetValue(owner.Name, out var ms))
                            foreach (var m in ms.Where(m => m.Name == name)) help.Signatures.Add(Substitute($"{m.Ret} {owner.Name}::{m.Name}{m.Args}", owner));
                        else if (ResolveClassOf(owner) is { } cls)
                            foreach (var m in MemberSymbols(cls, new HashSet<Symbol>()).Where(m => m.IsFunction && m.Name == name)) help.Signatures.Add(m.Signature);
                    }
                }
                else
                {
                    if (ctx.Cls != null)
                        foreach (var m in MemberSymbols(ctx.Cls, new HashSet<Symbol>()).Where(m => m.IsFunction && m.Name == name)) help.Signatures.Add(m.Signature);
                    foreach (var s in Index.ByName(name))
                    {
                        if (s.Kind == SymKind.Function || (s.Kind == SymKind.Macro && s.Args.Length > 0)) help.Signatures.Add(s.Signature);
                        else if (s.IsClassLike)
                            foreach (var c in s.Children.Where(c => c.Kind == SymKind.Constructor)) help.Signatures.Add(c.Signature);
                    }
                    foreach (var (n, sig) in Stl.Functions) if (n == name) help.Signatures.Add(sig);
                }
                var distinct = help.Signatures.Distinct().ToList();
                help.Signatures.Clear();
                help.Signatures.AddRange(distinct);
                return help.Signatures.Count > 0 ? help : null;
            }
        }
        return null;
    }

    // ===================== 跳转与悬停 =====================

    /// <summary>offset 处标识符对应的符号（局部变量、成员、全局）。</summary>
    public Symbol? SymbolAt(string path, string text, int offset, out string word, out StlMember? stlMember, out string stlOwner)
    {
        word = "";
        stlMember = null;
        stlOwner = "";
        var fi = ParseCurrent(path, text);
        var toks = fi.Tokens;
        int ti = toks.FindIndex(t => t.Offset <= offset && offset <= t.End && t.Kind == TokKind.Ident);
        if (ti < 0) return null;
        var tok = toks[ti];
        word = tok.Text;
        var w = word;
        var ctx = MakeContext(fi, tok.Offset);
        if (ti > 0 && (toks[ti - 1].Is(".") || toks[ti - 1].Is("->") || toks[ti - 1].Is("::")))
        {
            var op = toks[ti - 1].Text;
            var chain = ExtractChain(toks, ti - 2, out _);
            if (chain != null)
            {
                if (op == "::")
                {
                    var scope = chain[^1].Name;
                    var cls = FindClass(scope);
                    if (cls != null) return MemberSymbols(cls, new HashSet<Symbol>()).FirstOrDefault(m => m.Name == w);
                    return Index.ByName(w).FirstOrDefault(s => s.Parent?.Name == scope || s.Qualifier == scope);
                }
                var t = ResolveChain(chain, ctx);
                if (t != null)
                {
                    if (op == "->") t = ArrowTarget(t) ?? t;
                    else if (t.Pointer > 0) t = t.Deref()!;
                    if (Stl.Types.TryGetValue(t.Name, out var ms))
                    {
                        stlMember = ms.FirstOrDefault(m => m.Name == tok.Text);
                        stlOwner = t.ToString();
                        return null;
                    }
                    var cls = ResolveClassOf(t);
                    if (cls != null) return MemberSymbols(cls, new HashSet<Symbol>()).FirstOrDefault(m => m.Name == tok.Text);
                }
            }
            return null;
        }
        // 定义处本身：函数名/类名
        var self = fi.All().FirstOrDefault(s => s.Offset == tok.Offset && s.Name.EndsWith(tok.Text));
        if (self != null) return self;
        var param = fi.All().Where(s => s.IsFunction).SelectMany(f => f.Params).FirstOrDefault(p => p.Offset == tok.Offset && p.Name == w);
        if (param != null) return param;
        var local = ctx.Locals.LastOrDefault(l => l.Name == w);
        if (local != null) return local;
        if (ctx.Cls != null)
        {
            var m = MemberSymbols(ctx.Cls, new HashSet<Symbol>()).FirstOrDefault(x => x.Name == tok.Text);
            if (m != null) return m;
        }
        var all = Index.ByName(word).Where(s => s.Kind is not (SymKind.Local or SymKind.Parameter)).ToList();
        return all.FirstOrDefault(s => s.Parent == null || s.Parent.Kind == SymKind.Namespace) ?? all.FirstOrDefault();
    }

    /// <summary>跳转到定义（preferDeclaration=true 时跳到声明）。</summary>
    public SourceLocation? FindDefinition(string path, string text, int offset, bool preferDeclaration)
    {
        var sym = SymbolAt(path, text, offset, out var word, out _, out _);
        if (sym == null || string.IsNullOrEmpty(sym.File)) return null;
        var candidates = Related(sym);
        Symbol? target;
        if (preferDeclaration) target = candidates.FirstOrDefault(s => !s.IsDefinition) ?? candidates.FirstOrDefault();
        else target = candidates.FirstOrDefault(s => s.IsDefinition && s.BodyStart >= 0) ?? candidates.FirstOrDefault(s => s.IsDefinition) ?? candidates.FirstOrDefault();
        target ??= sym;
        // 已经位于目标处时，切换到另一处（声明 <-> 定义）
        if (string.Equals(target.File, path, StringComparison.OrdinalIgnoreCase) && target.Offset <= offset && offset <= target.Offset + target.Name.Length)
        {
            var other = candidates.FirstOrDefault(s => s != target);
            if (other != null) target = other;
        }
        return new SourceLocation(target.File, target.Line, 1);
    }

    /// <summary>与符号对应的所有声明/定义（例如类内声明和类外定义）。</summary>
    List<Symbol> Related(Symbol sym)
    {
        var list = new List<Symbol> { sym };
        if (sym.Kind is SymKind.Local or SymKind.Parameter) return list;
        foreach (var s in Index.ByName(sym.Name))
        {
            if (s == sym || s.Kind is SymKind.Local or SymKind.Parameter) continue;
            if (sym.IsFunction && s.IsFunction)
            {
                if (s.OwnerClassName == sym.OwnerClassName) list.Add(s);
            }
            else if (sym.IsType && s.IsType) list.Add(s);
            else if (sym.Kind == s.Kind && s.ScopeName == sym.ScopeName) list.Add(s);
            else if (sym.Kind == SymKind.Variable && s.Kind == SymKind.Variable) list.Add(s);
        }
        return list;
    }

    public string? Hover(string path, string text, int offset)
    {
        var sym = SymbolAt(path, text, offset, out var word, out var stl, out var owner);
        if (stl != null)
        {
            var t = TypeRef.Parse(owner) ?? new TypeRef { Name = owner };
            return Substitute(stl.IsField ? $"{stl.Ret} {t.Name}::{stl.Name}" : $"{stl.Ret} {t.Name}::{stl.Name}{stl.Args}", t) + "\n标准库 · " + owner;
        }
        if (sym == null)
        {
            foreach (var (n, sig) in Stl.Functions) if (n == word) return sig + "\n标准库函数";
            if (Stl.Objects.TryGetValue(word, out var ot)) return $"std::{ot} {word}\n标准库对象";
            return null;
        }
        var sigText = sym.Signature;
        if (sym.Kind is SymKind.Local or SymKind.Parameter or SymKind.Variable or SymKind.Field && sym.Type.Contains("auto"))
        {
            var fi = ParseCurrent(path, text);
            var inferred = TypeOfSymbol(sym, MakeContext(fi, offset));
            if (inferred != null) sigText = $"{inferred} {sym.Name}  (auto)";
        }
        var loc = string.IsNullOrEmpty(sym.File) ? "" : $" · {Path.GetFileName(sym.File)}:{sym.Line}";
        return $"{sigText}\n{sym.KindText}{loc}";
    }

    /// <summary>
    /// 重命名目标：与光标处标识符指向同一符号的所有位置（跳过注释、字符串、同名但不同的符号）。
    /// 局部变量/参数只在所在函数内查找。
    /// </summary>
    public List<Token> RenameTargets(string path, string text, int offset, out string word)
    {
        var result = new List<Token>();
        var sym = SymbolAt(path, text, offset, out word, out var stl, out _);
        if (word.Length == 0 || stl != null) return result;
        var fi = ParseCurrent(path, text);
        var wd = word;
        var candidates = fi.Tokens.Where(t => t.Kind == TokKind.Ident && t.Text == wd).ToList();
        if (sym == null) return candidates; // 未知符号：按文本重命名
        int lo = 0, hi = text.Length;
        if (sym.Kind is SymKind.Local or SymKind.Parameter)
        {
            var func = fi.All().FirstOrDefault(f => f.IsFunction && f.Params.Contains(sym)) ?? fi.FunctionAt(offset);
            if (func != null) { lo = func.Offset; hi = func.BodyEnd >= 0 ? func.BodyEnd + 1 : text.Length; }
        }
        var related = new HashSet<Symbol>(Related(sym));
        foreach (var t in candidates)
        {
            if (t.Offset < lo || t.Offset > hi) continue;
            if (candidates.Count > 3000) { result.Add(t); continue; }
            var s2 = SymbolAt(path, text, t.Offset, out _, out _, out _);
            if (s2 == null || s2 == sym || related.Contains(s2) || (s2.Name == sym.Name && s2.Kind == sym.Kind && s2.Line == sym.Line && s2.File == sym.File))
                result.Add(t);
        }
        return result;
    }

    /// <summary>当前文件中与 name 相同的标识符（跳过注释和字符串）。</summary>
    public static List<Token> Occurrences(string text, string name) =>
        CppLexer.Tokenize(text).Where(t => t.Kind == TokKind.Ident && t.Text == name).ToList();

    /// <summary>解析 #include 的文件路径。</summary>
    public static string? ResolveInclude(string fromFile, string name, bool isSystem, IEnumerable<string> includeDirs)
    {
        var dirs = new List<string>();
        if (!isSystem && !string.IsNullOrEmpty(fromFile)) dirs.Add(Path.GetDirectoryName(fromFile) ?? "");
        dirs.AddRange(includeDirs);
        foreach (var d in dirs)
        {
            try
            {
                var p = Path.GetFullPath(Path.Combine(d, name));
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        return null;
    }
}
