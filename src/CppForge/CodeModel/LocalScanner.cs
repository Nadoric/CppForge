namespace CppForge.CodeModel;

/// <summary>扫描函数体中到光标为止可见的局部变量（按花括号作用域）。</summary>
public static class LocalScanner
{
    sealed class Scope
    {
        public readonly List<Symbol> Syms = new();
        public int Kind; // 0 普通花括号，1 for 头部作用域，2 for 循环体花括号
    }

    public static List<Symbol> Scan(FileIndex fi, int bodyStart, int caret)
    {
        var toks = fi.Tokens;
        int first = toks.FindIndex(t => t.Offset >= bodyStart);
        if (first < 0) return new List<Symbol>();
        var scopes = new List<Scope> { new() };
        int i = first + 1; // 跳过函数体的 {
        int paren = 0;
        int forHeaderParen = -1;     // for( 所在的括号层
        bool afterForHeader = false;  // 刚结束 for(...) 头部
        while (i < toks.Count && toks[i].Offset < caret)
        {
            var t = toks[i];
            if (afterForHeader)
            {
                afterForHeader = false;
                if (t.Is("{")) { scopes.Add(new Scope { Kind = 2 }); i++; continue; }
            }
            if (t.Is("{")) { scopes.Add(new Scope()); i++; continue; }
            if (t.Is("}"))
            {
                if (scopes.Count > 1)
                {
                    var popped = scopes[^1];
                    scopes.RemoveAt(scopes.Count - 1);
                    if (popped.Kind == 2 && scopes.Count > 1 && scopes[^1].Kind == 1) scopes.RemoveAt(scopes.Count - 1);
                }
                i++;
                continue;
            }
            if (t.Is(";") && paren == 0 && forHeaderParen < 0 && scopes.Count > 1 && scopes[^1].Kind == 1)
            {
                scopes.RemoveAt(scopes.Count - 1); // 单语句 for 结束
                i++;
                continue;
            }
            if (t.Is("(")) paren++;
            if (t.Is(")"))
            {
                paren--;
                if (forHeaderParen >= 0 && paren < forHeaderParen) { forHeaderParen = -1; afterForHeader = true; }
            }
            bool stmtStart = i == first + 1 || (i > 0 && (toks[i - 1].Is(";") || toks[i - 1].Is("{") || toks[i - 1].Is("}")));
            if (i > 1 && toks[i - 1].Is("(") && toks[i - 2].Text is "for" or "if" or "while" or "switch")
            {
                stmtStart = true;
                if (toks[i - 2].Text == "for" && forHeaderParen < 0) { forHeaderParen = paren; scopes.Add(new Scope { Kind = 1 }); }
            }
            if (i > 1 && toks[i - 1].Is(":") && toks[i - 2].Kind == TokKind.Ident && toks[i - 2].Text is "public" or "private" or "default") stmtStart = true;
            if (stmtStart && t.Kind == TokKind.Ident)
            {
                int next = TryDecl(toks, i, caret, fi.Path, scopes[^1].Syms, inForHeader: forHeaderParen >= 0);
                if (next > i) { i = next; continue; }
            }
            i++;
        }
        return scopes.SelectMany(s => s.Syms).ToList();
    }

    static readonly HashSet<string> TypeKeywords = new() { "const", "volatile", "static", "register", "constexpr", "struct", "class", "enum", "union", "typename", "unsigned", "signed", "long", "short", "thread_local", "mutable" };

    /// <summary>尝试在 i 处解析一个局部变量声明；成功时返回声明结束后的位置。</summary>
    static int TryDecl(List<Token> toks, int i, int caret, string file, List<Symbol> output, bool inForHeader)
    {
        int j = i;
        var typeToks = new List<Token>();
        if (CppParser.StatementKeywords.Contains(toks[j].Text) && toks[j].Text != "auto") return i;
        while (j < toks.Count && toks[j].Kind == TokKind.Ident && TypeKeywords.Contains(toks[j].Text)) typeToks.Add(toks[j++]);
        if (j >= toks.Count) return i;
        // unsigned x; / long long y = 0;
        if (IsBuiltinOnly(typeToks) && toks[j].Kind == TokKind.Ident && !CppParser.BuiltinTypes.Contains(toks[j].Text)
            && j + 1 < toks.Count && (toks[j + 1].Is("=") || toks[j + 1].Is(";") || toks[j + 1].Is(",") || toks[j + 1].Is("[")))
            return ParseDeclarators(toks, j, caret, file, output, typeToks, inForHeader) is var r0 && r0 > j ? r0 : i;
        // 类型名：内置多词 / 限定名 / 模板
        if (toks[j].Is("::")) typeToks.Add(toks[j++]);
        if (j >= toks.Count || toks[j].Kind != TokKind.Ident || CppParser.StatementKeywords.Contains(toks[j].Text)) return typeToks.Count > 0 && IsBuiltinOnly(typeToks) ? ParseDeclarators(toks, j, caret, file, output, typeToks, inForHeader) : i;
        while (true)
        {
            if (j >= toks.Count || toks[j].Kind != TokKind.Ident) return i;
            typeToks.Add(toks[j++]);
            while (j < toks.Count && toks[j].Kind == TokKind.Ident && CppParser.BuiltinTypes.Contains(toks[j].Text) && CppParser.BuiltinTypes.Contains(typeToks[^1].Text))
                typeToks.Add(toks[j++]);
            if (j < toks.Count && toks[j].Is("<"))
            {
                int k = MatchAngle(toks, j);
                if (k < 0) return i;
                typeToks.AddRange(toks.Skip(j).Take(k - j + 1));
                j = k + 1;
            }
            if (j < toks.Count && toks[j].Is("::")) { typeToks.Add(toks[j++]); continue; }
            break;
        }
        while (j < toks.Count && toks[j].Kind == TokKind.Ident && toks[j].Text is "const" or "volatile") typeToks.Add(toks[j++]);
        return ParseDeclarators(toks, j, caret, file, output, typeToks, inForHeader) is var r && r > j ? r : i;
    }

    static bool IsBuiltinOnly(List<Token> t) => t.Any(x => x.Text is "unsigned" or "signed" or "long" or "short");

    static int ParseDeclarators(List<Token> toks, int j, int caret, string file, List<Symbol> output, List<Token> typeToks, bool inForHeader)
    {
        var baseType = CppParser.Join(typeToks);
        int start = j;
        bool any = false;
        while (j < toks.Count)
        {
            var stars = "";
            while (j < toks.Count && (toks[j].Is("*") || toks[j].Is("&") || toks[j].Is("&&"))) { stars += toks[j].Text; j++; }
            if (j >= toks.Count || toks[j].Kind != TokKind.Ident || CppParser.BuiltinTypes.Contains(toks[j].Text)) return any ? j : start;
            var name = toks[j];
            j++;
            if (j >= toks.Count) return any ? j : start;
            var nt = toks[j];
            if (!(nt.Is("=") || nt.Is(";") || nt.Is(",") || nt.Is("(") || nt.Is("[") || nt.Is("{") || (inForHeader && nt.Is(":")) || (inForHeader && nt.Is(")"))))
                return any ? j : start;
            // 区分函数调用 f(x); 与声明 T x(…)；此处 name 前已经有类型，所以是声明
            var sym = new Symbol { Name = name.Text, Kind = SymKind.Local, Type = baseType + stars, Line = name.Line, Offset = name.Offset, File = file, IsDefinition = true };
            int arr = 0;
            while (j < toks.Count && toks[j].Is("["))
            {
                int k = j; int d = 0;
                for (; k < toks.Count; k++) { if (toks[k].Is("[")) d++; else if (toks[k].Is("]") && --d == 0) break; }
                arr++;
                j = k + 1;
            }
            if (arr > 0) sym.Type += string.Concat(Enumerable.Repeat("[]", arr));
            if (name.Offset < caret) { output.Add(sym); any = true; }
            if (j >= toks.Count) return j;
            if (inForHeader && toks[j].Is(":"))
            {
                // 范围 for
                int k = j + 1, d = 0;
                var expr = new List<Token>();
                for (; k < toks.Count; k++)
                {
                    if (toks[k].Is("(")) d++;
                    else if (toks[k].Is(")")) { if (d == 0) break; d--; }
                    expr.Add(toks[k]);
                }
                sym.IsRangeFor = true;
                sym.InitExpr = CppParser.Join(expr);
                return k;
            }
            // 初始化器
            if (toks[j].Is("=") || toks[j].Is("(") || toks[j].Is("{"))
            {
                bool isEq = toks[j].Is("=");
                int k = isEq ? j + 1 : j, d = 0;
                var init = new List<Token>();
                for (; k < toks.Count; k++)
                {
                    var t = toks[k];
                    if (t.Is("(") || t.Is("[") || t.Is("{")) d++;
                    else if (t.Is(")") || t.Is("]") || t.Is("}")) { if (d == 0) break; d--; if (d == 0 && !isEq) { init.Add(t); k++; break; } }
                    else if (d == 0 && (t.Is(",") || t.Is(";"))) break;
                    init.Add(t);
                }
                if (isEq) sym.InitExpr = CppParser.Join(init);
                else if (baseType == "auto" && init.Count > 2) sym.InitExpr = CppParser.Join(init.Skip(1).Take(init.Count - 2));
                j = k;
            }
            if (j < toks.Count && toks[j].Is(",")) { j++; continue; }
            return j;
        }
        return j;
    }

    static int MatchAngle(List<Token> toks, int open)
    {
        int d = 0;
        for (int k = open; k < toks.Count && k < open + 200; k++)
        {
            var t = toks[k];
            if (t.Is("<")) d++;
            else if (t.Is(">") && --d == 0) return k;
            else if (t.Is(";") || t.Is("{") || t.Is("}") || t.Is("=") || t.Is("&&") || t.Is("||")) return -1;
        }
        return -1;
    }
}
