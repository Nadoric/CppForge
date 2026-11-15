namespace CppForge.CodeModel;

/// <summary>STL 成员描述。返回类型中的占位符：T=第一个模板参数，U=第二个，VT=元素类型，IT=迭代器，self=自身类型。</summary>
public sealed record StlMember(string Name, string Args, string Ret, bool IsField = false)
{
    public string Signature(string owner) => IsField ? $"{Ret} {Name}" : $"{Ret} {owner}::{Name}{Args}";
}

public static class Stl
{
    static StlMember M(string n, string a, string r) => new(n, a, r);
    static StlMember F(string n, string r) => new(n, "", r, true);

    static readonly StlMember[] Common = { M("size", "()", "size_t"), M("empty", "()", "bool"), M("clear", "()", "void"), M("swap", "(self& other)", "void") };
    static readonly StlMember[] Iterable = { M("begin", "()", "IT"), M("end", "()", "IT"), M("rbegin", "()", "IT"), M("rend", "()", "IT"), M("cbegin", "()", "IT"), M("cend", "()", "IT") };

    static StlMember[] Seq(params StlMember[] extra) => Common.Concat(Iterable).Concat(extra).ToArray();

    public static readonly Dictionary<string, StlMember[]> Types = new()
    {
        ["vector"] = Seq(M("push_back", "(const T& value)", "void"), M("emplace_back", "(Args&&... args)", "T&"), M("pop_back", "()", "void"),
            M("front", "()", "T&"), M("back", "()", "T&"), M("at", "(size_t pos)", "T&"), M("insert", "(iterator pos, const T& value)", "IT"),
            M("erase", "(iterator pos)", "IT"), M("resize", "(size_t count, const T& value = T())", "void"), M("reserve", "(size_t capacity)", "void"),
            M("assign", "(size_t count, const T& value)", "void"), M("data", "()", "T*"), M("capacity", "()", "size_t"), M("shrink_to_fit", "()", "void"),
            M("emplace", "(iterator pos, Args&&... args)", "IT")),
        ["deque"] = Seq(M("push_back", "(const T& value)", "void"), M("push_front", "(const T& value)", "void"), M("emplace_back", "(Args&&... args)", "T&"),
            M("emplace_front", "(Args&&... args)", "T&"), M("pop_back", "()", "void"), M("pop_front", "()", "void"), M("front", "()", "T&"), M("back", "()", "T&"),
            M("at", "(size_t pos)", "T&"), M("insert", "(iterator pos, const T& value)", "IT"), M("erase", "(iterator pos)", "IT"), M("resize", "(size_t count)", "void")),
        ["list"] = Seq(M("push_back", "(const T& value)", "void"), M("push_front", "(const T& value)", "void"), M("emplace_back", "(Args&&... args)", "T&"),
            M("pop_back", "()", "void"), M("pop_front", "()", "void"), M("front", "()", "T&"), M("back", "()", "T&"), M("insert", "(iterator pos, const T& value)", "IT"),
            M("erase", "(iterator pos)", "IT"), M("sort", "()", "void"), M("reverse", "()", "void"), M("unique", "()", "void"), M("remove", "(const T& value)", "void"),
            M("merge", "(list& other)", "void"), M("splice", "(iterator pos, list& other)", "void")),
        ["forward_list"] = Seq(M("push_front", "(const T& value)", "void"), M("pop_front", "()", "void"), M("front", "()", "T&")),
        ["array"] = Seq(M("front", "()", "T&"), M("back", "()", "T&"), M("at", "(size_t pos)", "T&"), M("fill", "(const T& value)", "void"), M("data", "()", "T*")),
        ["string"] = Seq(M("length", "()", "size_t"), M("substr", "(size_t pos = 0, size_t count = npos)", "string"), M("find", "(const string& str, size_t pos = 0)", "size_t"),
            M("rfind", "(const string& str, size_t pos = npos)", "size_t"), M("find_first_of", "(const string& chars, size_t pos = 0)", "size_t"),
            M("find_last_of", "(const string& chars, size_t pos = npos)", "size_t"), M("find_first_not_of", "(const string& chars, size_t pos = 0)", "size_t"),
            M("c_str", "()", "const char*"), M("data", "()", "const char*"), M("push_back", "(char ch)", "void"), M("pop_back", "()", "void"),
            M("append", "(const string& str)", "string&"), M("insert", "(size_t pos, const string& str)", "string&"), M("erase", "(size_t pos = 0, size_t count = npos)", "string&"),
            M("replace", "(size_t pos, size_t count, const string& str)", "string&"), M("compare", "(const string& str)", "int"), M("front", "()", "char&"),
            M("back", "()", "char&"), M("at", "(size_t pos)", "char&"), M("resize", "(size_t count, char ch = '\\0')", "void"), M("reserve", "(size_t capacity)", "void"),
            M("starts_with", "(const string& prefix)", "bool"), M("ends_with", "(const string& suffix)", "bool"), M("contains", "(const string& str)", "bool")),
        ["map"] = MapLike(),
        ["unordered_map"] = MapLike(),
        ["multimap"] = MapLike(),
        ["set"] = SetLike(),
        ["unordered_set"] = SetLike(),
        ["multiset"] = SetLike(),
        ["pair"] = new[] { F("first", "T"), F("second", "U"), M("swap", "(pair& other)", "void") },
        ["queue"] = new[] { M("push", "(const T& value)", "void"), M("emplace", "(Args&&... args)", "void"), M("pop", "()", "void"), M("front", "()", "T&"), M("back", "()", "T&"), M("size", "()", "size_t"), M("empty", "()", "bool") },
        ["stack"] = new[] { M("push", "(const T& value)", "void"), M("emplace", "(Args&&... args)", "void"), M("pop", "()", "void"), M("top", "()", "T&"), M("size", "()", "size_t"), M("empty", "()", "bool") },
        ["priority_queue"] = new[] { M("push", "(const T& value)", "void"), M("emplace", "(Args&&... args)", "void"), M("pop", "()", "void"), M("top", "()", "const T&"), M("size", "()", "size_t"), M("empty", "()", "bool") },
        ["bitset"] = new[] { M("set", "(size_t pos, bool value = true)", "self&"), M("reset", "(size_t pos)", "self&"), M("flip", "(size_t pos)", "self&"), M("test", "(size_t pos)", "bool"),
            M("count", "()", "size_t"), M("size", "()", "size_t"), M("any", "()", "bool"), M("none", "()", "bool"), M("all", "()", "bool"), M("to_string", "()", "string"),
            M("to_ulong", "()", "unsigned long"), M("to_ullong", "()", "unsigned long long") },
        ["unique_ptr"] = new[] { M("get", "()", "T*"), M("reset", "(T* ptr = nullptr)", "void"), M("release", "()", "T*") },
        ["shared_ptr"] = new[] { M("get", "()", "T*"), M("reset", "(T* ptr = nullptr)", "void"), M("use_count", "()", "long") },
        ["optional"] = new[] { M("value", "()", "T&"), M("has_value", "()", "bool"), M("value_or", "(U&& default_value)", "T"), M("reset", "()", "void"), M("emplace", "(Args&&... args)", "T&") },
        ["istream"] = new[] { M("get", "()", "int"), M("getline", "(char* s, streamsize count)", "istream&"), M("ignore", "(streamsize count = 1, int delim = EOF)", "istream&"),
            M("peek", "()", "int"), M("eof", "()", "bool"), M("fail", "()", "bool"), M("clear", "()", "void"), M("tie", "(ostream* os)", "ostream*"), M("read", "(char* s, streamsize count)", "istream&") },
        ["ostream"] = new[] { M("put", "(char ch)", "ostream&"), M("flush", "()", "ostream&"), M("write", "(const char* s, streamsize count)", "ostream&"),
            M("precision", "(streamsize n)", "streamsize"), M("width", "(streamsize n)", "streamsize"), M("setf", "(fmtflags flags)", "fmtflags"), M("tie", "(ostream* os)", "ostream*") },
        ["ios"] = new[] { M("sync_with_stdio", "(bool sync = true)", "bool") },
        ["ios_base"] = new[] { M("sync_with_stdio", "(bool sync = true)", "bool") },
        ["__iter"] = Array.Empty<StlMember>(),
    };

    static StlMember[] MapLike() => Seq(M("insert", "(const pair<K, V>& value)", "void"), M("emplace", "(Args&&... args)", "void"), M("find", "(const K& key)", "IT"),
        M("count", "(const K& key)", "size_t"), M("erase", "(const K& key)", "size_t"), M("at", "(const K& key)", "U&"), M("lower_bound", "(const K& key)", "IT"),
        M("upper_bound", "(const K& key)", "IT"), M("contains", "(const K& key)", "bool"));

    static StlMember[] SetLike() => Seq(M("insert", "(const T& value)", "void"), M("emplace", "(Args&&... args)", "void"), M("find", "(const T& key)", "IT"),
        M("count", "(const T& key)", "size_t"), M("erase", "(const T& key)", "size_t"), M("lower_bound", "(const T& key)", "IT"), M("upper_bound", "(const T& key)", "IT"),
        M("contains", "(const T& key)", "bool"));

    public static bool IsMap(string n) => n is "map" or "unordered_map" or "multimap";

    /// <summary>全局对象。</summary>
    public static readonly Dictionary<string, string> Objects = new()
    {
        ["cin"] = "istream", ["cout"] = "ostream", ["cerr"] = "ostream", ["clog"] = "ostream",
    };

    /// <summary>常用库函数签名（用于参数提示和悬停）。</summary>
    public static readonly (string Name, string Sig)[] Functions =
    {
        ("printf", "int printf(const char* format, ...)"), ("scanf", "int scanf(const char* format, ...)"),
        ("sprintf", "int sprintf(char* buffer, const char* format, ...)"), ("sscanf", "int sscanf(const char* buffer, const char* format, ...)"),
        ("fprintf", "int fprintf(FILE* stream, const char* format, ...)"), ("fscanf", "int fscanf(FILE* stream, const char* format, ...)"),
        ("puts", "int puts(const char* str)"), ("getchar", "int getchar()"), ("putchar", "int putchar(int ch)"),
        ("fopen", "FILE* fopen(const char* filename, const char* mode)"), ("fclose", "int fclose(FILE* stream)"),
        ("freopen", "FILE* freopen(const char* filename, const char* mode, FILE* stream)"), ("fgets", "char* fgets(char* str, int count, FILE* stream)"),
        ("strlen", "size_t strlen(const char* str)"), ("strcpy", "char* strcpy(char* dest, const char* src)"), ("strncpy", "char* strncpy(char* dest, const char* src, size_t count)"),
        ("strcmp", "int strcmp(const char* lhs, const char* rhs)"), ("strncmp", "int strncmp(const char* lhs, const char* rhs, size_t count)"),
        ("strcat", "char* strcat(char* dest, const char* src)"), ("strstr", "char* strstr(const char* str, const char* substr)"), ("strchr", "char* strchr(const char* str, int ch)"),
        ("memset", "void* memset(void* dest, int ch, size_t count)"), ("memcpy", "void* memcpy(void* dest, const void* src, size_t count)"),
        ("memcmp", "int memcmp(const void* lhs, const void* rhs, size_t count)"), ("malloc", "void* malloc(size_t size)"), ("calloc", "void* calloc(size_t num, size_t size)"),
        ("realloc", "void* realloc(void* ptr, size_t new_size)"), ("free", "void free(void* ptr)"), ("exit", "void exit(int exit_code)"),
        ("abs", "int abs(int n)"), ("fabs", "double fabs(double x)"), ("sqrt", "double sqrt(double x)"), ("pow", "double pow(double base, double exp)"),
        ("floor", "double floor(double x)"), ("ceil", "double ceil(double x)"), ("round", "double round(double x)"), ("log", "double log(double x)"),
        ("log2", "double log2(double x)"), ("log10", "double log10(double x)"), ("exp", "double exp(double x)"), ("sin", "double sin(double x)"),
        ("cos", "double cos(double x)"), ("tan", "double tan(double x)"), ("atan2", "double atan2(double y, double x)"), ("hypot", "double hypot(double x, double y)"),
        ("rand", "int rand()"), ("srand", "void srand(unsigned seed)"), ("time", "time_t time(time_t* arg)"), ("clock", "clock_t clock()"),
        ("atoi", "int atoi(const char* str)"), ("atof", "double atof(const char* str)"), ("isdigit", "int isdigit(int ch)"), ("isalpha", "int isalpha(int ch)"),
        ("isspace", "int isspace(int ch)"), ("toupper", "int toupper(int ch)"), ("tolower", "int tolower(int ch)"), ("system", "int system(const char* command)"),
        ("sort", "void sort(RandomIt first, RandomIt last, Compare comp = less<>())"), ("stable_sort", "void stable_sort(RandomIt first, RandomIt last, Compare comp = less<>())"),
        ("reverse", "void reverse(BidirIt first, BidirIt last)"), ("unique", "ForwardIt unique(ForwardIt first, ForwardIt last)"),
        ("lower_bound", "ForwardIt lower_bound(ForwardIt first, ForwardIt last, const T& value)"), ("upper_bound", "ForwardIt upper_bound(ForwardIt first, ForwardIt last, const T& value)"),
        ("binary_search", "bool binary_search(ForwardIt first, ForwardIt last, const T& value)"), ("find", "InputIt find(InputIt first, InputIt last, const T& value)"),
        ("count", "size_t count(InputIt first, InputIt last, const T& value)"), ("fill", "void fill(ForwardIt first, ForwardIt last, const T& value)"),
        ("max", "const T& max(const T& a, const T& b)"), ("min", "const T& min(const T& a, const T& b)"), ("swap", "void swap(T& a, T& b)"),
        ("max_element", "ForwardIt max_element(ForwardIt first, ForwardIt last)"), ("min_element", "ForwardIt min_element(ForwardIt first, ForwardIt last)"),
        ("accumulate", "T accumulate(InputIt first, InputIt last, T init)"), ("next_permutation", "bool next_permutation(BidirIt first, BidirIt last)"),
        ("prev_permutation", "bool prev_permutation(BidirIt first, BidirIt last)"), ("gcd", "T gcd(T a, T b)"), ("lcm", "T lcm(T a, T b)"),
        ("__gcd", "T __gcd(T a, T b)"), ("make_pair", "pair<T1, T2> make_pair(T1 first, T2 second)"), ("getline", "istream& getline(istream& input, string& str, char delim = '\\n')"),
        ("to_string", "string to_string(T value)"), ("stoi", "int stoi(const string& str, size_t* pos = nullptr, int base = 10)"),
        ("stoll", "long long stoll(const string& str, size_t* pos = nullptr, int base = 10)"), ("stod", "double stod(const string& str)"),
        ("iota", "void iota(ForwardIt first, ForwardIt last, T value)"), ("memmove", "void* memmove(void* dest, const void* src, size_t count)"),
        ("setprecision", "setprecision(int n)"), ("setw", "setw(int n)"), ("fixed", "ios_base& fixed(ios_base& str)"),
    };

    public static readonly string[] StdNames =
    {
        "vector", "string", "map", "set", "unordered_map", "unordered_set", "multimap", "multiset", "pair", "queue", "stack", "deque", "list",
        "priority_queue", "array", "bitset", "tuple", "optional", "unique_ptr", "shared_ptr", "make_unique", "make_shared", "function",
        "cin", "cout", "cerr", "endl", "ios", "ios_base", "greater", "less", "numeric_limits", "move", "forward", "string_view", "istream", "ostream",
        "stringstream", "istringstream", "ostringstream", "fixed", "setprecision", "setw", "abs", "sqrt", "pow",
    };
}
