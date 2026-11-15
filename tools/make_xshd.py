# 生成 C/C++ 语法高亮定义（深色/浅色）
import os
out = os.path.join(os.path.dirname(__file__), "..", "src", "CppForge", "Highlighting")
kw = """alignas alignof asm auto break case catch class const consteval constexpr constinit const_cast continue co_await co_return co_yield
decltype default delete do dynamic_cast else enum explicit export extern for friend goto if inline mutable namespace new noexcept
operator private protected public register reinterpret_cast requires return sizeof static static_assert static_cast struct switch
template this thread_local throw try typedef typeid typename union using virtual volatile while concept final override""".split()
types = """bool char char8_t char16_t char32_t double float int long short signed unsigned void wchar_t size_t ptrdiff_t
int8_t int16_t int32_t int64_t uint8_t uint16_t uint32_t uint64_t string vector map set unordered_map unordered_set pair
queue stack deque list priority_queue array bitset tuple optional variant FILE""".split()
consts = "true false nullptr NULL EOF".split()
std = "std cin cout cerr endl printf scanf puts getchar putchar malloc free memset memcpy strlen strcmp sort min max swap".split()
themes = {
 "Dark": dict(comment="#6A9955", string="#CE9178", char="#D7BA7D", number="#B5CEA8", kw="#C586C0", type="#4EC9B0", const="#569CD6",
              pre="#E8A35A", std="#DCDCAA", op="#D4D4D4", func="#DCDCAA", esc="#D7BA7D"),
 "Light": dict(comment="#3C8D3C", string="#A31515", char="#B5651D", number="#098658", kw="#AF00DB", type="#267F99", const="#0000FF",
              pre="#B25F00", std="#795E26", op="#383A42", func="#795E26", esc="#EE0000"),
}
def words(lst):
    return "\n".join(f"      <Word>{w}</Word>" for w in lst)
for name, c in themes.items():
    x = f'''<?xml version="1.0"?>
<SyntaxDefinition name="C++-{name}" extensions=".c;.h;.cpp;.hpp;.cc;.cxx;.hh" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
  <Color name="Comment" foreground="{c['comment']}" fontStyle="italic"/>
  <Color name="String" foreground="{c['string']}"/>
  <Color name="Char" foreground="{c['char']}"/>
  <Color name="Escape" foreground="{c['esc']}"/>
  <Color name="Number" foreground="{c['number']}"/>
  <Color name="Keyword" foreground="{c['kw']}" fontWeight="bold"/>
  <Color name="Type" foreground="{c['type']}"/>
  <Color name="Constant" foreground="{c['const']}"/>
  <Color name="Preprocessor" foreground="{c['pre']}"/>
  <Color name="Std" foreground="{c['std']}"/>
  <Color name="Function" foreground="{c['func']}"/>
  <Color name="Operator" foreground="{c['op']}"/>
  <RuleSet name="StringRules">
    <Span color="Escape" begin="\\\\" end="."/>
  </RuleSet>
  <RuleSet>
    <Span color="Comment" begin="//" />
    <Span color="Comment" multiline="true" begin="/\\*" end="\\*/" />
    <Span color="String" ruleSet="StringRules"><Begin>R?"</Begin><End>"</End></Span>
    <Span color="Char" ruleSet="StringRules"><Begin>'</Begin><End>'</End></Span>
    <Span color="Preprocessor" begin="^\\s*\\#\\s*include" end="$">
      <RuleSet>
        <Span color="String" begin="&lt;" end="&gt;"/>
        <Span color="String" begin="&quot;" end="&quot;"/>
      </RuleSet>
    </Span>
    <Rule color="Preprocessor">^\\s*\\#\\s*[a-z]+</Rule>
    <Keywords color="Keyword">
{words(kw)}
    </Keywords>
    <Keywords color="Type">
{words(types)}
    </Keywords>
    <Keywords color="Constant">
{words(consts)}
    </Keywords>
    <Keywords color="Std">
{words(std)}
    </Keywords>
    <Rule color="Function">\\b[A-Za-z_]\\w*(?=\\s*\\()</Rule>
    <Rule color="Number">\\b0[xX][0-9a-fA-F']+[uUlL]*\\b|\\b0[bB][01']+[uUlL]*\\b|(\\b\\d[\\d']*\\.?\\d*|\\.\\d+)([eE][+-]?\\d+)?[fFuUlL]*\\b</Rule>
    <Rule color="Operator">[?,.;()\\[\\]{{}}+\\-/%*&lt;&gt;^=~!|&amp;:]+</Rule>
  </RuleSet>
</SyntaxDefinition>
'''
    open(os.path.join(out, f"Cpp-{name}.xshd"), "w", encoding="utf-8").write(x)
print("ok")
