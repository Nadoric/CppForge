using System.Text;

namespace CppForge.Services;

/// <summary>GDB/MI 输出中的元组 {a=..., b=...}。</summary>
public sealed class MiTuple : List<KeyValuePair<string, object>>
{
    public object? this[string key] => this.FirstOrDefault(kv => kv.Key == key).Value;
    public string Str(string key) => this[key] as string ?? "";
    public MiTuple? Tuple(string key) => this[key] as MiTuple;
    public List<object> List(string key) => this[key] as List<object> ?? new List<object>();
}

/// <summary>最小 GDB/MI 记录解析器。</summary>
public static class MiParser
{
    /// <summary>解析 "class,a=..,b=.." 中逗号之后的结果列表。</summary>
    public static MiTuple ParseResults(string s, int pos)
    {
        var t = new MiTuple();
        while (pos < s.Length)
        {
            if (s[pos] == ',') { pos++; continue; }
            var kv = ParseResult(s, ref pos);
            if (kv == null) break;
            t.Add(kv.Value);
        }
        return t;
    }

    static KeyValuePair<string, object>? ParseResult(string s, ref int pos)
    {
        int eq = s.IndexOf('=', pos);
        if (eq < 0) return null;
        var key = s.Substring(pos, eq - pos);
        pos = eq + 1;
        var val = ParseValue(s, ref pos);
        return new KeyValuePair<string, object>(key, val);
    }

    static object ParseValue(string s, ref int pos)
    {
        if (pos >= s.Length) return "";
        char c = s[pos];
        if (c == '"') return ParseCString(s, ref pos);
        if (c == '{')
        {
            pos++;
            var t = new MiTuple();
            while (pos < s.Length && s[pos] != '}')
            {
                if (s[pos] == ',') { pos++; continue; }
                var kv = ParseResult(s, ref pos);
                if (kv == null) break;
                t.Add(kv.Value);
            }
            pos++;
            return t;
        }
        if (c == '[')
        {
            pos++;
            var list = new List<object>();
            while (pos < s.Length && s[pos] != ']')
            {
                if (s[pos] == ',') { pos++; continue; }
                char d = s[pos];
                if (d == '"' || d == '{' || d == '[') list.Add(ParseValue(s, ref pos));
                else
                {
                    var kv = ParseResult(s, ref pos);
                    if (kv == null) break;
                    // 形如 [frame={...},frame={...}]，保留值
                    list.Add(kv.Value.Value);
                }
            }
            pos++;
            return list;
        }
        // 非标准值：读到 , } ]
        int start = pos;
        while (pos < s.Length && s[pos] != ',' && s[pos] != '}' && s[pos] != ']') pos++;
        return s.Substring(start, pos - start);
    }

    public static string ParseCString(string s, ref int pos)
    {
        var bytes = new List<byte>();
        pos++; // "
        while (pos < s.Length)
        {
            char c = s[pos++];
            if (c == '"') break;
            if (c == '\\' && pos < s.Length)
            {
                char e = s[pos++];
                switch (e)
                {
                    case 'n': bytes.Add((byte)'\n'); break;
                    case 't': bytes.Add((byte)'\t'); break;
                    case 'r': bytes.Add((byte)'\r'); break;
                    case '"': bytes.Add((byte)'"'); break;
                    case '\\': bytes.Add((byte)'\\'); break;
                    default:
                        if (e >= '0' && e <= '7')
                        {
                            int v = e - '0';
                            for (int i = 0; i < 2 && pos < s.Length && s[pos] >= '0' && s[pos] <= '7'; i++) v = v * 8 + (s[pos++] - '0');
                            bytes.Add((byte)v);
                        }
                        else bytes.AddRange(Encoding.UTF8.GetBytes(e.ToString()));
                        break;
                }
            }
            else bytes.AddRange(Encoding.UTF8.GetBytes(c.ToString()));
        }
        var arr = bytes.ToArray();
        return SmartLineReader.Decode(arr, 0, arr.Length);
    }
}

