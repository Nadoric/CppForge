using System.Text;

namespace CppForge.CodeModel;

/// <summary>
/// 轻量级 C/C++ 结构解析器：识别命名空间、类/结构体/联合体/枚举、函数（含类外定义）、
/// 全局变量、成员、typedef/using 别名、宏和 #include。不做完整语义分析，遇到无法识别的写法会跳过。
/// </summary>
public static class CppParser
{
    public static readonly HashSet<string> Specifiers = new()
    {
        "static", "inline", "constexpr", "consteval", "constinit", "extern", "virtual", "explicit", "mutable",
        "thread_local", "register", "friend", "__inline", "__forceinline", "_Noreturn", "[[nodiscard]]",
    };

    public static readonly HashSet<string> StatementKeywords = new()
    {
        "return", "delete", "throw", "goto", "case", "else", "new", "sizeof", "if", "while", "do", "switch", "for",
        "break", "continue", "using", "typedef", "co_return", "co_await", "co_yield", "default", "public", "private",
        "protected", "namespace", "template", "operator", "this", "alignof", "decltype", "static_assert", "typeid",
        "static_cast", "dynamic_cast", "const_cast", "reinterpret_cast", "true", "false", "nullptr", "try", "catch",
    };

    public static readonly HashSet<string> BuiltinTypes = new()
    {
        "void", "bool", "char", "short", "int", "long", "float", "double", "signed", "unsigned", "wchar_t",
        "char8_t", "char16_t", "char32_t", "auto", "size_t", "_Bool", "__int128",
    };

    public static FileIndex Parse(string path, string text)
    {
        var comments = new List<CommentInfo>();
        var tokens = CppLexer.Tokenize(text, comments);
        var fi = new FileIndex { Path = path, Text = text, Tokens = tokens };
        fi.Comments.AddRange(comments);
        var p = new State(tokens, fi);
        try { p.ParseBlock(null, "", false); } catch { /* 解析失败时保留已得到的结果 */ }
        return fi;
    }

    sealed class State
    {
        readonly List<Token> _t;
        readonly FileIndex _fi;
        int _pos;
        public State(List<Token> t, FileIndex fi) { _t = t; _fi = fi; }

        Token? Peek(int k = 0) => _pos + k < _t.Count ? _t[_pos + k] : null;
        bool PeekIs(string s, int k = 0) => Peek(k) is { } t && t.Is(s);

        void Add(Symbol? container, Symbol s)
        {
            s.File = _fi.Path;
            s.Parent = container;
            if (container != null) container.Children.Add(s);
            else _fi.Symbols.Add(s);
        }

        public void ParseBlock(Symbol? container, string access, bool untilBrace)
        {
            while (_pos < _t.Count)
            {
                var t = _t[_pos];
                if (untilBrace && t.Is("}")) { _pos++; return; }
                if (t.Kind == TokKind.Preproc) { Preproc(t, container); _pos++; continue; }
                if (t.Is(";")) { _pos++; continue; }
                if (t.Is("{")) { SkipBalanced(); continue; }
                if (t.Is("}")) { _pos++; continue; } // 多余的右括号
                if (t.Kind == TokKind.Ident)
                {
                    switch (t.Text)
                    {
                        case "namespace": ParseNamespace(container); continue;
                        case "template": SkipTemplateHeader(); continue;
                        case "public" or "private" or "protected" when PeekIs(":", 1):
                            access = t.Text; _pos += 2; continue;
                        case "using": ParseUsing(container); continue;
                        case "typedef": ParseTypedef(container, access); continue;
                        case "static_assert": SkipStatement(); continue;
                        case "friend": SkipStatement(); continue;
                        case "extern" when Peek(1) is { Kind: TokKind.String } && PeekIs("{", 2):
                            _pos += 3; ParseBlock(container, access, true); continue;
                    }
                }
                int before = _pos;
                ParseDeclaration(container, access);
                if (_pos == before) _pos++;
            }
        }

        void Preproc(Token t, Symbol? container)
        {
            var s = t.Text;
            if (s.StartsWith("define"))
            {
                var rest = s[6..].TrimStart();
                int i = 0;
                while (i < rest.Length && CppLexer.IsIdentChar(rest[i])) i++;
                if (i == 0) return;
                var m = new Symbol { Name = rest[..i], Kind = SymKind.Macro, Line = t.Line, Offset = t.Offset, IsDefinition = true };
                var after = rest[i..];
                if (after.StartsWith('('))
                {
                    int close = after.IndexOf(')');
                    if (close > 0) { m.Args = after[..(close + 1)]; after = after[(close + 1)..]; }
                }
                m.MacroValue = after.Trim();
                if (m.MacroValue.Length > 120) m.MacroValue = m.MacroValue[..120] + "…";
                Add(null, m);
            }
            else if (s.StartsWith("include"))
            {
                var rest = s[7..].Trim();
                if (rest.Length > 2 && rest[0] == '"')
                {
                    int e = rest.IndexOf('"', 1);
                    if (e > 0) _fi.Includes.Add(new IncludeInfo(rest[1..e], false, t.Line));
                }
                else if (rest.Length > 2 && rest[0] == '<')
                {
                    int e = rest.IndexOf('>');
                    if (e > 0) _fi.Includes.Add(new IncludeInfo(rest[1..e], true, t.Line));
                }
            }
        }

        void SkipBalanced()
        {
            // 当前为 { ( [ 之一
            var open = _t[_pos].Text;
            string close = open == "{" ? "}" : open == "(" ? ")" : "]";
            int depth = 0;
            while (_pos < _t.Count)
            {
                var t = _t[_pos++];
                if (t.Kind is TokKind.String or TokKind.Char) continue;
                if (t.Text == open) depth++;
                else if (t.Text == close && --depth == 0) return;
            }
        }

        void SkipStatement()
        {
            while (_pos < _t.Count)
            {
                var t = _t[_pos];
                if (t.Is(";")) { _pos++; return; }
                if (t.Is("{")) { SkipBalanced(); if (PeekIs(";")) _pos++; return; }
                if (t.Is("(") || t.Is("[")) { SkipBalanced(); continue; }
                if (t.Is("}")) return;
                _pos++;
            }
        }

        void SkipTemplateHeader()
        {
            _pos++; // template
            if (!PeekIs("<")) return;
            int depth = 0;
            while (_pos < _t.Count)
            {
                var t = _t[_pos++];
                if (t.Is("<")) depth++;
                else if (t.Is(">") && --depth == 0) return;
                else if (t.Is(">=") ) { if (--depth == 0) return; }
                else if (t.Is("(")) { _pos--; SkipBalanced(); }
                else if (t.Is(";") || t.Is("{")) { _pos--; return; }
            }
        }

        void ParseNamespace(Symbol? container)
        {
            var start = _t[_pos];
            _pos++;
            var names = new List<string>();
            while (Peek() is { Kind: TokKind.Ident } id)
            {
                if (id.Text == "inline") { _pos++; continue; }
                names.Add(id.Text);
                _pos++;
                if (PeekIs("::")) _pos++; else break;
            }
            if (PeekIs("=")) { SkipStatement(); return; }
            if (!PeekIs("{")) { SkipStatement(); return; }
            int bodyStart = _t[_pos].Offset;
            _pos++;
            if (names.Count == 0) { ParseBlock(container, "", true); return; }
            Symbol? outer = container, inner = container;
            foreach (var n in names)
            {
                var ns = new Symbol { Name = n, Kind = SymKind.Namespace, Line = start.Line, Offset = start.Offset, IsDefinition = true, BodyStart = bodyStart };
                Add(inner, ns);
                inner = ns;
            }
            ParseBlock(inner, "", true);
            var endTok = _t[Math.Min(_pos, _t.Count) - 1];
            for (var s = inner; s != null && s != outer; s = s.Parent) { s.BodyEnd = endTok.Offset; s.EndLine = endTok.Line; }
        }

        void ParseUsing(Symbol? container)
        {
            var start = _t[_pos];
            if (PeekIs("namespace", 1)) { SkipStatement(); return; }
            if (Peek(1) is { Kind: TokKind.Ident } name && PeekIs("=", 2))
            {
                _pos += 3;
                var sb = new StringBuilder();
                while (_pos < _t.Count && !_t[_pos].Is(";")) { Append(sb, _t[_pos]); _pos++; }
                _pos++;
                Add(container, new Symbol { Name = name.Text, Kind = SymKind.Typedef, Type = sb.ToString(), Line = start.Line, Offset = name.Offset, IsDefinition = true });
                return;
            }
            SkipStatement();
        }

        void ParseTypedef(Symbol? container, string access)
        {
            var start = _t[_pos];
            _pos++;
            if (Peek() is { Kind: TokKind.Ident } k && k.Text is "struct" or "class" or "union" or "enum")
            {
                int save = _pos;
                var cls = TryParseClassOrEnum(container, access, isTypedef: true);
                if (cls != null)
                {
                    // } Name, *PName;
                    bool first = true;
                    while (_pos < _t.Count && !_t[_pos].Is(";"))
                    {
                        var t = _t[_pos];
                        if (t.Kind == TokKind.Ident)
                        {
                            bool ptr = _pos > 0 && _t[_pos - 1].Is("*");
                            if (first && cls.Name.StartsWith("<anonymous") && !ptr) { cls.Name = t.Text; }
                            else Add(container, new Symbol { Name = t.Text, Kind = SymKind.Typedef, Type = cls.Name + (ptr ? "*" : ""), Line = t.Line, Offset = t.Offset, IsDefinition = true });
                            first = false;
                        }
                        _pos++;
                    }
                    _pos++;
                    return;
                }
                _pos = save;
            }
            var toks = new List<Token>();
            while (_pos < _t.Count && !_t[_pos].Is(";"))
            {
                if (_t[_pos].Is("{")) { SkipBalanced(); continue; }
                toks.Add(_t[_pos++]);
            }
            _pos++;
            if (toks.Count == 0) return;
            // 函数指针 typedef int (*Fn)(int);
            for (int i = 0; i + 2 < toks.Count; i++)
                if (toks[i].Is("(") && toks[i + 1].Is("*") && toks[i + 2].Kind == TokKind.Ident)
                {
                    Add(container, new Symbol { Name = toks[i + 2].Text, Kind = SymKind.Typedef, Type = Join(toks), Line = toks[i + 2].Line, Offset = toks[i + 2].Offset, IsDefinition = true });
                    return;
                }
            int nameIdx = toks.FindLastIndex(t => t.Kind == TokKind.Ident);
            if (nameIdx <= 0) return;
            var type = Join(toks.Take(nameIdx)) + Join(toks.Skip(nameIdx + 1).Where(t => t.Is("[") || t.Is("]")));
            Add(container, new Symbol { Name = toks[nameIdx].Text, Kind = SymKind.Typedef, Type = type, Line = toks[nameIdx].Line, Offset = toks[nameIdx].Offset, IsDefinition = true });
        }

        /// <summary>当前位于 struct/class/union/enum。若是定义则解析并返回符号，否则恢复位置返回 null。</summary>
        Symbol? TryParseClassOrEnum(Symbol? container, string access, bool isTypedef = false)
        {
            int save = _pos;
            var kw = _t[_pos];
            _pos++;
            bool isEnum = kw.Text == "enum";
            if (isEnum && Peek() is { } ec && (ec.Text == "class" || ec.Text == "struct")) _pos++;
            // 跳过属性 / 导出宏
            while (PeekIs("[")) SkipBalanced();
            string name = "";
            Token nameTok = kw;
            while (Peek() is { Kind: TokKind.Ident } id && id.Text != "final")
            {
                name = id.Text; nameTok = id; _pos++;
                if (PeekIs("::")) _pos++; else break;
                if (PeekIs("<")) break;
            }
            if (PeekIs("<")) { _pos = save; return null; } // 模板特化，跳过
            if (PeekIs("final")) _pos++;
            var bases = new List<string>();
            if (PeekIs(":") )
            {
                _pos++;
                var cur = new StringBuilder();
                int angle = 0;
                while (_pos < _t.Count && !(_t[_pos].Is("{") && angle == 0) && !_t[_pos].Is(";"))
                {
                    var t = _t[_pos++];
                    if (t.Is("<")) angle++;
                    if (t.Is(">")) angle--;
                    if (isEnum) continue;
                    if (t.Is(",") && angle == 0) { if (cur.Length > 0) bases.Add(cur.ToString()); cur.Clear(); continue; }
                    if (t.Text is "public" or "private" or "protected" or "virtual") continue;
                    Append(cur, t);
                }
                if (cur.Length > 0) bases.Add(cur.ToString());
            }
            if (!PeekIs("{")) { _pos = save; return null; }
            var kind = kw.Text switch { "class" => SymKind.Class, "struct" => SymKind.Struct, "union" => SymKind.Union, _ => SymKind.Enum };
            var sym = new Symbol
            {
                Name = name.Length > 0 ? name : $"<anonymous {kw.Text}>",
                Kind = kind, Line = nameTok.Line, Offset = nameTok.Offset, IsDefinition = true, Access = access,
                BodyStart = _t[_pos].Offset,
            };
            sym.Bases.AddRange(bases.Select(b => b.Trim()));
            Add(container, sym);
            _pos++;
            if (isEnum)
            {
                // 枚举值
                bool expectName = true;
                while (_pos < _t.Count && !_t[_pos].Is("}"))
                {
                    var t = _t[_pos];
                    if (expectName && t.Kind == TokKind.Ident)
                    {
                        var ev = new Symbol { Name = t.Text, Kind = SymKind.EnumValue, Line = t.Line, Offset = t.Offset, IsDefinition = true, Type = sym.Name };
                        Add(sym, ev);
                        expectName = false;
                        if (PeekIs("=", 1))
                        {
                            _pos += 2;
                            var sb = new StringBuilder();
                            int depth = 0;
                            while (_pos < _t.Count && !((_t[_pos].Is(",") || _t[_pos].Is("}")) && depth == 0))
                            {
                                if (_t[_pos].Is("(")) depth++;
                                if (_t[_pos].Is(")")) depth--;
                                Append(sb, _t[_pos++]);
                            }
                            ev.MacroValue = sb.ToString();
                            continue;
                        }
                    }
                    else if (t.Is(",")) expectName = true;
                    _pos++;
                }
                if (_pos < _t.Count) { sym.BodyEnd = _t[_pos].Offset; sym.EndLine = _t[_pos].Line; _pos++; }
            }
            else
            {
                ParseBlock(sym, kind == SymKind.Class ? "private" : "public", true);
                var end = _t[Math.Min(_pos, _t.Count) - 1];
                sym.BodyEnd = end.Offset;
                sym.EndLine = end.Line;
            }
            return sym;
        }

        void ParseDeclaration(Symbol? container, string access)
        {
            int start = _pos;
            bool isStatic = false;
            while (Peek() is { Kind: TokKind.Ident } sp && Specifiers.Contains(sp.Text)) { if (sp.Text == "static") isStatic = true; _pos++; }
            while (PeekIs("[") && PeekIs("[", 1)) SkipBalanced();
            if (Peek() is { Kind: TokKind.Ident } kw && kw.Text is "struct" or "class" or "union" or "enum")
            {
                var cls = TryParseClassOrEnum(container, access);
                if (cls != null)
                {
                    if (PeekIs(";")) { _pos++; return; }
                    // struct X {...} a, b;
                    ParseDeclaratorsAfterType(container, access, cls.Name, isStatic);
                    return;
                }
                // 前置声明 struct X;
                if (Peek(1) is { Kind: TokKind.Ident } && PeekIs(";", 2)) { _pos += 3; return; }
            }

            // 收集一条声明
            var decl = new List<Token>();
            int paren = 0, angle = 0;
            bool seenAssign = false, seenParen = false, initList = false;
            char terminator = '\0';
            while (_pos < _t.Count)
            {
                var t = _t[_pos];
                if (t.Kind == TokKind.Preproc) { _pos++; continue; }
                if (paren == 0 && angle == 0)
                {
                    if (t.Is(";")) { terminator = ';'; _pos++; break; }
                    if (t.Is("}")) { break; }
                    if (t.Is("{"))
                    {
                        var prev = decl.Count > 0 ? decl[^1] : default;
                        bool prevIdent = decl.Count > 0 && (prev.Kind == TokKind.Ident || prev.Is(">") || prev.Is("]"));
                        if (seenAssign || (initList ? prev.Kind == TokKind.Ident : (prevIdent && !seenParen && prev.Text is not ("const" or "override" or "final" or "noexcept"))))
                        {
                            int s = _pos;
                            SkipBalanced();
                            decl.Add(new Token(TokKind.Punct, "{}", t.Offset, t.Line));
                            continue;
                        }
                        terminator = '{';
                        break;
                    }
                    if (t.Is("=") && !(decl.Count > 0 && decl[^1].Is("operator"))) seenAssign = true;
                    if (t.Is(":") && decl.Count > 0 && decl[^1].Is(")") && seenParen && !seenAssign) initList = true;
                }
                if (t.Is("(") || t.Is("[")) { if (paren == 0 && angle == 0 && t.Is("(")) seenParen = true; paren++; }
                else if (t.Is(")") || t.Is("]")) paren = Math.Max(0, paren - 1);
                else if (paren == 0 && !seenAssign && t.Is("<") && decl.Count > 0 && decl[^1].Kind == TokKind.Ident && !decl[^1].Is("operator")) angle++;
                else if (paren == 0 && angle > 0 && t.Is(">")) angle--;
                else if (paren == 0 && angle > 0 && t.Is(">=")) angle--;
                decl.Add(t);
                _pos++;
                if (decl.Count > 4000) break;
            }
            if (decl.Count == 0)
            {
                if (terminator == '{') SkipBalanced();
                return;
            }
            AnalyzeDeclaration(container, access, decl, terminator, isStatic);
        }

        void ParseDeclaratorsAfterType(Symbol? container, string access, string typeName, bool isStatic)
        {
            var toks = new List<Token>();
            while (_pos < _t.Count && !_t[_pos].Is(";") && !_t[_pos].Is("}"))
            {
                if (_t[_pos].Is("{") || _t[_pos].Is("(")) { SkipBalanced(); continue; }
                toks.Add(_t[_pos++]);
            }
            if (PeekIs(";")) _pos++;
            foreach (var part in SplitTopLevel(toks, ","))
            {
                int nameIdx = part.FindLastIndex(t => t.Kind == TokKind.Ident && !CppParser.Specifiers.Contains(t.Text));
                int eq = part.FindIndex(t => t.Is("="));
                if (eq >= 0) nameIdx = part.Take(eq).ToList().FindLastIndex(t => t.Kind == TokKind.Ident);
                if (nameIdx < 0) continue;
                var stars = string.Concat(part.Take(nameIdx).Where(t => t.Is("*") || t.Is("&")).Select(t => t.Text));
                var arr = part.Skip(nameIdx + 1).Count(t => t.Is("["));
                AddVariable(container, access, typeName + stars + string.Concat(Enumerable.Repeat("[]", arr)), part[nameIdx], isStatic);
            }
        }

        void AnalyzeDeclaration(Symbol? container, string access, List<Token> decl, char terminator, bool isStatic)
        {
            if (decl[0].Kind != TokKind.Ident && !decl[0].Is("::") && !decl[0].Is("~"))
            {
                if (terminator == '{') SkipBalanced();
                return;
            }
            // 第一个顶层 '('
            int pIdx = -1, depthA = 0;
            for (int i = 0; i < decl.Count; i++)
            {
                var t = decl[i];
                if (t.Is("=")) break;
                if (t.Is("<") && i > 0 && decl[i - 1].Kind == TokKind.Ident && !decl[i - 1].Is("operator")) depthA++;
                else if (t.Is(">") && depthA > 0) depthA--;
                else if (t.Is("(") && depthA == 0) { pIdx = i; break; }
            }
            if (pIdx > 0 && TryFunction(container, access, decl, pIdx, terminator, isStatic)) return;
            if (terminator == '{') { SkipBalanced(); return; }
            // 变量
            var parts = SplitTopLevel(decl, ",");
            string baseType = "";
            for (int pi = 0; pi < parts.Count; pi++)
            {
                var part = parts[pi];
                int stop = part.FindIndex(t => t.Is("=") || t.Is("[") || t.Is("{}") || t.Is("(") || t.Is(":"));
                var head = stop >= 0 ? part.Take(stop).ToList() : part;
                int nameIdx = head.FindLastIndex(t => t.Kind == TokKind.Ident);
                if (nameIdx < 0) continue;
                var name = head[nameIdx];
                if (CppParser.BuiltinTypes.Contains(name.Text) || CppParser.StatementKeywords.Contains(name.Text)) continue;
                int arr = stop >= 0 ? part.Skip(stop).TakeWhile(t => !t.Is("=")).Count(t => t.Is("[")) : 0;
                string type;
                if (pi == 0)
                {
                    var typeToks = head.Take(nameIdx).Where(t => !CppParser.Specifiers.Contains(t.Text)).ToList();
                    if (typeToks.Count == 0) return; // 不是声明（例如宏调用、表达式）
                    var noPtr = typeToks.Where(t => !t.Is("*") && !t.Is("&") && !t.Is("&&")).ToList();
                    if (noPtr.Count == 0) return;
                    baseType = Join(noPtr);
                    type = Join(typeToks);
                }
                else
                {
                    if (baseType.Length == 0) return;
                    type = baseType + string.Concat(head.Take(nameIdx).Where(t => t.Is("*") || t.Is("&")).Select(t => t.Text));
                }
                type += string.Concat(Enumerable.Repeat("[]", arr));
                var v = AddVariable(container, access, type, name, isStatic);
                if (type.Trim() == "auto" && stop >= 0 && part[stop].Is("="))
                    v.InitExpr = Join(part.Skip(stop + 1));
            }
        }

        Symbol AddVariable(Symbol? container, string access, string type, Token name, bool isStatic)
        {
            var v = new Symbol
            {
                Name = name.Text, Kind = container is { IsClassLike: true } ? SymKind.Field : SymKind.Variable,
                Type = type.Trim(), Line = name.Line, Offset = name.Offset, IsDefinition = true, Access = access, IsStatic = isStatic,
            };
            Add(container, v);
            return v;
        }

        bool TryFunction(Symbol? container, string access, List<Token> decl, int pIdx, char terminator, bool isStatic)
        {
            var nameTok = decl[pIdx - 1];
            int nameStart = pIdx - 1;
            string name;
            // operator 重载
            int opIdx = decl.FindIndex(0, pIdx, t => t.Is("operator"));
            if (opIdx >= 0)
            {
                name = "operator" + string.Concat(decl.Skip(opIdx + 1).Take(pIdx - opIdx - 1).Select(t => t.Text));
                if (pIdx + 1 < decl.Count && decl[pIdx].Is("(") && decl[pIdx + 1].Is(")") && opIdx == pIdx - 1)
                {
                    // operator()(...)
                    int p2 = decl.FindIndex(pIdx + 2, t => t.Is("("));
                    if (p2 > 0) { name = "operator()"; pIdx = p2; }
                }
                nameTok = decl[opIdx];
                nameStart = opIdx;
            }
            else
            {
                if (nameTok.Kind != TokKind.Ident) return false;
                if (CppParser.StatementKeywords.Contains(nameTok.Text) || CppParser.BuiltinTypes.Contains(nameTok.Text)) return false;
                // 函数指针变量 int (*fp)(int)
                name = nameTok.Text;
                if (nameStart > 0 && decl[nameStart - 1].Is("~")) { name = "~" + name; nameStart--; }
            }
            // 限定名 A::B::f
            var quals = new List<string>();
            int q = nameStart;
            while (q >= 2 && decl[q - 1].Is("::") && decl[q - 2].Kind == TokKind.Ident)
            {
                quals.Insert(0, decl[q - 2].Text);
                q -= 2;
            }
            while (q >= 1 && decl[q - 1].Is("::")) q--; // ::f
            var retToks = decl.Take(q).Where(t => !CppParser.Specifiers.Contains(t.Text)).ToList();
            // 去掉 template<...>（类内模板成员）
            int closeIdx = FindClose(decl, pIdx);
            if (closeIdx < 0) return false;
            var paramToks = decl.Skip(pIdx + 1).Take(closeIdx - pIdx - 1).ToList();

            bool insideClass = container is { IsClassLike: true };
            string owner = quals.Count > 0 ? quals[^1] : insideClass ? container!.Name : "";
            bool isCtor = owner.Length > 0 && (name == owner || name == "~" + owner);
            if (retToks.Count == 0 && !isCtor)
            {
                // 无返回类型：宏调用或普通调用表达式
                return false;
            }
            if (!isCtor && !LooksLikeParams(paramToks)) return false;

            var sym = new Symbol
            {
                Name = name,
                Kind = isCtor ? (name.StartsWith('~') ? SymKind.Destructor : SymKind.Constructor)
                      : insideClass || quals.Count > 0 ? SymKind.Method : SymKind.Function,
                Type = Join(retToks),
                Line = nameTok.Line,
                Offset = nameTok.Offset,
                Access = access,
                IsStatic = isStatic,
                Qualifier = string.Join("::", quals),
            };
            if (quals.Count > 0 && !insideClass && sym.Kind == SymKind.Method)
            {
                // 可能是命名空间限定的普通函数，查找时再按类名解析
            }
            var args = new StringBuilder("(");
            var parts = SplitTopLevel(paramToks, ",");
            for (int i = 0; i < parts.Count; i++)
            {
                var part = parts[i];
                if (i > 0) args.Append(", ");
                args.Append(Join(part));
                int eq = part.FindIndex(t => t.Is("="));
                var head = eq >= 0 ? part.Take(eq).ToList() : part;
                int arrIdx = head.FindIndex(t => t.Is("["));
                var core = arrIdx >= 0 ? head.Take(arrIdx).ToList() : head;
                if (core.Count >= 2 && core[^1].Kind == TokKind.Ident && !CppParser.BuiltinTypes.Contains(core[^1].Text) && core[^1].Text != "const")
                {
                    var pType = Join(core.Take(core.Count - 1)) + (arrIdx >= 0 ? "*" : "");
                    sym.Params.Add(new Symbol { Name = core[^1].Text, Kind = SymKind.Parameter, Type = pType, Line = core[^1].Line, Offset = core[^1].Offset, File = _fi.Path, IsDefinition = true });
                }
            }
            args.Append(')');
            sym.Args = args.ToString() == "(void)" ? "()" : args.ToString();
            var suffix = decl.Skip(closeIdx + 1).TakeWhile(t => !t.Is(":") || !insideClass && false).ToList();
            var suffixText = Join(suffix.TakeWhile(t => !t.Is(":")));
            if (suffixText.Contains("const")) sym.Suffix = " const";
            int arrow = suffix.FindIndex(t => t.Is("->"));
            if (arrow >= 0 && (sym.Type == "auto" || sym.Type == "")) sym.Type = Join(suffix.Skip(arrow + 1).TakeWhile(t => !t.Is("{}") && !t.Is("=")));
            foreach (var p in sym.Params) p.Parent = sym;
            Add(container, sym);
            if (terminator == '{')
            {
                sym.IsDefinition = true;
                sym.BodyStart = _t[_pos].Offset;
                SkipBalanced();
                var end = _t[Math.Min(_pos, _t.Count) - 1];
                sym.BodyEnd = end.Offset;
                sym.EndLine = end.Line;
            }
            else
            {
                sym.IsDefinition = suffixText.Contains("= default") || suffixText.Contains("=default");
            }
            return true;
        }

        static bool LooksLikeParams(List<Token> toks)
        {
            if (toks.Count == 0) return true;
            foreach (var part in SplitTopLevel(toks, ","))
            {
                if (part.Count == 0) return false;
                if (part[0].Kind is TokKind.Number or TokKind.String or TokKind.Char) return false;
                if (part.Count == 1)
                {
                    var t = part[0];
                    if (t.Is("...")) continue;
                    if (t.Kind != TokKind.Ident) return false;
                    if (!CppParser.BuiltinTypes.Contains(t.Text) && !char.IsUpper(t.Text[0]) && !t.Text.EndsWith("_t") && !Stl.Types.ContainsKey(t.Text)) return false;
                }
                else if (part[0].Kind == TokKind.Punct && !part[0].Is("::") ) return false;
            }
            return true;
        }

        static int FindClose(List<Token> toks, int open)
        {
            int d = 0;
            for (int i = open; i < toks.Count; i++)
            {
                if (toks[i].Is("(")) d++;
                else if (toks[i].Is(")") && --d == 0) return i;
            }
            return -1;
        }
    }

    public static List<List<Token>> SplitTopLevel(List<Token> toks, string sep)
    {
        var res = new List<List<Token>>();
        var cur = new List<Token>();
        int paren = 0, angle = 0;
        for (int i = 0; i < toks.Count; i++)
        {
            var t = toks[i];
            if (t.Is("(") || t.Is("[") || t.Is("{")) paren++;
            else if (t.Is(")") || t.Is("]") || t.Is("}")) paren--;
            else if (paren == 0 && t.Is("<") && i > 0 && toks[i - 1].Kind == TokKind.Ident) angle++;
            else if (paren == 0 && t.Is(">") && angle > 0) angle--;
            if (paren == 0 && angle == 0 && t.Is(sep)) { res.Add(cur); cur = new List<Token>(); continue; }
            cur.Add(t);
        }
        if (cur.Count > 0 || res.Count > 0) res.Add(cur);
        return res;
    }

    public static string Join(IEnumerable<Token> toks)
    {
        var sb = new StringBuilder();
        foreach (var t in toks) Append(sb, t);
        return sb.ToString();
    }

    static void Append(StringBuilder sb, Token t)
    {
        if (sb.Length > 0)
        {
            char last = sb[^1];
            bool needSpace = (CppLexer.IsIdentChar(last) && t.Text.Length > 0 && CppLexer.IsIdentChar(t.Text[0]))
                             || (t.Is("*") || t.Is("&")) && CppLexer.IsIdentChar(last) && false;
            if (t.Text is "=" || last == '=' || last == ',') needSpace = true;
            if (needSpace) sb.Append(' ');
        }
        sb.Append(t.Text);
    }
}
