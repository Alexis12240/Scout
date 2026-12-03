using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Scout.Core;

/// <summary>Token classification for source code syntax highlighting.</summary>
public enum SyntaxKind
{
    Plain,
    Keyword,
    TypeName,
    String,
    Comment,
    Number,
    Preprocessor,
    Attribute
}

/// <summary>Non-overlapping character span within a single source line.</summary>
public readonly record struct SyntaxSpan(int Start, int Length, SyntaxKind Kind);

/// <summary>Languages supported by <see cref="CodeSyntaxHighlighter"/>.</summary>
public enum SyntaxLanguage
{
    Plain,
    CSharp,
    Cpp,
    Python,
    JavaScript,
    TypeScript,
    Rust,
    Go,
    Java,
    Kotlin,
    Swift,
    Json,
    Xml,
    Css,
    PowerShell,
    Bash,
    Sql,
    Markdown
}

/// <summary>Immutable per-line lexer state carrying multi-line comment/string context across lines.</summary>
public readonly record struct SyntaxLineState(byte Mode, byte SubMode = 0, byte Depth = 0)
{
    public static SyntaxLineState Normal => default;
}

/// <summary>Fast, allocation-conscious single-pass per-line syntax tokenizer with multi-line comment and string state.</summary>
public static class CodeSyntaxHighlighter
{
    const byte ModeNormal = 0;
    const byte ModeBlockComment = 1;       // /* ... */ (Depth = nesting for Rust/Kotlin/Swift)
    const byte ModePsBlockComment = 2;     // <# ... #>
    const byte ModeXmlComment = 3;         // <!-- ... -->
    const byte ModeMultilineString = 4;    // SubMode identifies delimiter
    const byte ModeXmlTag = 5;             // Inside <tag ... >
    const byte ModeMarkdownFence = 6;      // Inside ``` or ~~~ block (SubMode = inner SyntaxLanguage, Depth = 0 for ```, 1 for ~~~)

    const byte StrVerbatimDouble = 1;      // C# @"..."
    const byte StrTripleDouble = 2;        // Python / C# / Java / Kotlin / Swift """..."""
    const byte StrTripleSingle = 3;        // Python '''...'''
    const byte StrBacktick = 4;            // JS / TS / Go `...`
    const byte StrRustRaw = 5;             // Rust r#"..."# (Depth = hash count)
    const byte StrPsHereDouble = 6;        // PowerShell @"..."@
    const byte StrPsHereSingle = 7;        // PowerShell @'...'@
    const byte StrSqlSingle = 8;           // SQL '...'
    const byte StrCppRaw = 9;              // C++ R"(...)"

    const int MaxTokenizedLineLength = 16_384;

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> CSharpKeywords = MakeSet(
        "abstract", "as", "async", "await", "base", "break", "case", "catch", "checked", "class", "const", "continue",
        "default", "delegate", "do", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "for",
        "foreach", "get", "goto", "if", "implicit", "in", "init", "interface", "internal", "is", "lock", "namespace",
        "new", "null", "operator", "out", "override", "params", "partial", "private", "protected", "public", "readonly",
        "record", "ref", "required", "return", "scoped", "sealed", "set", "sizeof", "stackalloc", "static", "struct",
        "switch", "this", "throw", "true", "try", "typeof", "unchecked", "unsafe", "using", "var", "virtual", "void",
        "volatile", "when", "where", "while", "with", "yield", "and", "or", "not", "file", "nameof");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> CSharpTypes = MakeSet(
        "bool", "byte", "sbyte", "char", "decimal", "double", "float", "int", "uint", "nint", "nuint", "long", "ulong",
        "object", "short", "ushort", "string", "dynamic", "Task", "ValueTask", "Span", "ReadOnlySpan", "Memory",
        "List", "Dictionary", "HashSet", "StringBuilder", "CancellationToken", "Guid", "DateTime", "TimeSpan");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> CppKeywords = MakeSet(
        "alignas", "alignof", "auto", "break", "case", "catch", "class", "const", "consteval", "constexpr", "constinit",
        "continue", "co_await", "co_return", "co_yield", "decltype", "default", "delete", "do", "else", "enum",
        "explicit", "export", "extern", "false", "final", "for", "friend", "goto", "if", "inline", "mutable",
        "namespace", "new", "noexcept", "nullptr", "operator", "override", "private", "protected", "public", "register",
        "reinterpret_cast", "requires", "return", "sizeof", "static", "static_assert", "static_cast", "struct", "switch",
        "template", "this", "thread_local", "throw", "true", "try", "typedef", "typeid", "typename", "union", "using",
        "virtual", "void", "volatile", "while", "dynamic_cast", "const_cast", "concept",
        "HIGH", "LOW", "INPUT", "OUTPUT", "INPUT_PULLUP", "LED_BUILTIN");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> CppTypes = MakeSet(
        "bool", "char", "char8_t", "char16_t", "char32_t", "wchar_t", "short", "int", "long", "signed", "unsigned",
        "float", "double", "size_t", "ptrdiff_t", "int8_t", "int16_t", "int32_t", "int64_t", "uint8_t", "uint16_t",
        "uint32_t", "uint64_t", "intptr_t", "uintptr_t", "byte", "word", "boolean", "String", "Serial", "std");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> PythonKeywords = MakeSet(
        "False", "None", "True", "and", "as", "assert", "async", "await", "break", "case", "class", "continue", "def",
        "del", "elif", "else", "except", "finally", "for", "from", "global", "if", "import", "in", "is", "lambda",
        "match", "nonlocal", "not", "or", "pass", "raise", "return", "try", "while", "with", "yield", "self", "cls");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> PythonTypes = MakeSet(
        "int", "float", "str", "bool", "bytes", "bytearray", "list", "dict", "set", "frozenset", "tuple", "object",
        "type", "Any", "Optional", "Union", "Callable", "Sequence", "Mapping", "Iterable", "Path", "Exception");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> JsTsKeywords = MakeSet(
        "as", "async", "await", "break", "case", "catch", "class", "const", "continue", "debugger", "declare", "default",
        "delete", "do", "else", "enum", "export", "extends", "false", "finally", "for", "from", "function", "get", "if",
        "implements", "import", "in", "infer", "instanceof", "interface", "is", "keyof", "let", "module", "namespace",
        "new", "null", "of", "override", "package", "private", "protected", "public", "readonly", "return", "satisfies",
        "set", "static", "super", "switch", "this", "throw", "true", "try", "type", "typeof", "undefined", "var", "void",
        "while", "with", "yield");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> JsTsTypes = MakeSet(
        "any", "boolean", "bigint", "never", "number", "object", "string", "symbol", "unknown", "Array", "Promise",
        "Map", "Set", "Record", "Partial", "Readonly", "Date", "RegExp", "Error", "HTMLElement", "Uint8Array");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> RustKeywords = MakeSet(
        "as", "async", "await", "break", "const", "continue", "crate", "dyn", "else", "enum", "extern", "false", "fn",
        "for", "if", "impl", "in", "let", "loop", "match", "mod", "move", "mut", "pub", "ref", "return", "self", "Self",
        "static", "struct", "super", "trait", "true", "type", "unsafe", "use", "where", "while");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> RustTypes = MakeSet(
        "bool", "char", "str", "i8", "i16", "i32", "i64", "i128", "isize", "u8", "u16", "u32", "u64", "u128", "usize",
        "f32", "f64", "Option", "Result", "Vec", "String", "Box", "Arc", "Rc", "HashMap", "HashSet", "Some", "None", "Ok", "Err");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> GoKeywords = MakeSet(
        "break", "case", "chan", "const", "continue", "default", "defer", "else", "fallthrough", "for", "func", "go",
        "goto", "if", "import", "interface", "map", "package", "range", "return", "select", "struct", "switch", "type",
        "var", "true", "false", "nil", "iota");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> GoTypes = MakeSet(
        "any", "bool", "byte", "comparable", "complex64", "complex128", "error", "float32", "float64", "int", "int8",
        "int16", "int32", "int64", "rune", "string", "uint", "uint8", "uint16", "uint32", "uint64", "uintptr");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> JavaKeywords = MakeSet(
        "abstract", "assert", "break", "case", "catch", "class", "const", "continue", "default", "do", "else", "enum",
        "extends", "false", "final", "finally", "for", "if", "implements", "import", "instanceof", "interface", "native",
        "new", "null", "package", "private", "protected", "public", "record", "return", "sealed", "static", "strictfp",
        "super", "switch", "synchronized", "this", "throw", "throws", "transient", "true", "try", "var", "void",
        "volatile", "while", "yield", "permits");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> JavaTypes = MakeSet(
        "boolean", "byte", "char", "double", "float", "int", "long", "short", "String", "Object", "Integer", "Long",
        "Double", "Boolean", "List", "Map", "Set", "Optional", "Stream");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> KotlinKeywords = MakeSet(
        "abstract", "actual", "annotation", "as", "break", "by", "catch", "class", "companion", "const", "constructor",
        "continue", "crossinline", "data", "do", "else", "enum", "expect", "external", "false", "final", "finally", "for",
        "fun", "get", "if", "import", "in", "infix", "init", "inline", "inner", "interface", "internal", "is", "lateinit",
        "noinline", "null", "object", "open", "operator", "out", "override", "package", "private", "protected", "public",
        "reified", "return", "sealed", "set", "super", "suspend", "tailrec", "this", "throw", "true", "try", "typealias",
        "typeof", "val", "var", "vararg", "when", "where", "while");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> KotlinTypes = MakeSet(
        "Any", "Boolean", "Byte", "Char", "Double", "Float", "Int", "Long", "Nothing", "Short", "String", "Unit",
        "List", "MutableList", "Map", "Set", "Pair", "Sequence");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> SwiftKeywords = MakeSet(
        "actor", "any", "as", "associatedtype", "async", "await", "break", "case", "catch", "class", "continue",
        "default", "defer", "deinit", "do", "else", "enum", "extension", "fallthrough", "false", "fileprivate", "for",
        "func", "guard", "if", "import", "in", "indirect", "infix", "init", "inout", "internal", "is", "isolated", "let",
        "mutating", "nil", "nonisolated", "nonmutating", "open", "operator", "optional", "override", "postfix", "prefix",
        "private", "protocol", "public", "repeat", "required", "rethrows", "return", "self", "Self", "some", "static",
        "struct", "subscript", "super", "switch", "throw", "throws", "true", "try", "typealias", "unowned", "var",
        "weak", "where", "while");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> SwiftTypes = MakeSet(
        "Any", "AnyObject", "Array", "Bool", "Character", "Dictionary", "Double", "Float", "Int", "Int8", "Int16",
        "Int32", "Int64", "Optional", "Result", "Set", "String", "UInt", "Void");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> PowerShellKeywords = MakeSetIgnoreCase(
        "begin", "break", "catch", "class", "continue", "data", "do", "dynamicparam", "else", "elseif", "end", "enum",
        "exit", "filter", "finally", "for", "foreach", "from", "function", "hidden", "if", "in", "param", "process",
        "return", "static", "switch", "throw", "trap", "try", "until", "using", "var", "while", "workflow");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> BashKeywords = MakeSet(
        "if", "then", "else", "elif", "fi", "for", "in", "do", "done", "while", "until", "case", "esac", "function",
        "return", "local", "export", "readonly", "declare", "unset", "shift", "exit", "break", "continue", "set",
        "source", "true", "false", "echo", "printf", "cd", "rem", "call", "goto", "setlocal", "endlocal");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> SqlKeywords = MakeSetIgnoreCase(
        "SELECT", "FROM", "WHERE", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "ON", "AS", "INSERT",
        "INTO", "VALUES", "UPDATE", "SET", "DELETE", "CREATE", "ALTER", "DROP", "TABLE", "INDEX", "VIEW", "TRIGGER",
        "DATABASE", "SCHEMA", "IF", "NOT", "EXISTS", "PRIMARY", "KEY", "FOREIGN", "REFERENCES", "UNIQUE", "CHECK",
        "DEFAULT", "NULL", "AND", "OR", "IN", "IS", "LIKE", "GLOB", "BETWEEN", "ORDER", "BY", "GROUP", "HAVING",
        "LIMIT", "OFFSET", "ASC", "DESC", "DISTINCT", "UNION", "ALL", "EXCEPT", "INTERSECT", "CASE", "WHEN", "THEN",
        "ELSE", "END", "WITH", "RECURSIVE", "BEGIN", "COMMIT", "ROLLBACK", "TRANSACTION", "PRAGMA", "VACUUM", "EXPLAIN",
        "QUERY", "PLAN", "CAST", "COALESCE", "COUNT", "SUM", "AVG", "MIN", "MAX", "AUTOINCREMENT", "WITHOUT", "ROWID",
        "VIRTUAL", "USING", "FTS5", "MATCH", "CONFLICT", "DO", "NOTHING", "REPLACE", "TRUE", "FALSE");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> SqlTypes = MakeSetIgnoreCase(
        "INT", "INTEGER", "BIGINT", "SMALLINT", "TINYINT", "REAL", "FLOAT", "DOUBLE", "NUMERIC", "DECIMAL", "TEXT",
        "VARCHAR", "NVARCHAR", "CHAR", "BLOB", "BOOLEAN", "BOOL", "DATE", "DATETIME", "TIMESTAMP", "UUID", "JSON", "JSONB");

    static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> CssKeywords = MakeSetIgnoreCase(
        "important", "flex", "grid", "none", "auto", "inherit", "initial", "unset", "solid", "dashed", "dotted",
        "block", "inline", "inline-block", "relative", "absolute", "fixed", "sticky", "hidden", "visible", "scroll",
        "center", "left", "right", "top", "bottom", "bold", "normal", "italic", "transparent", "currentColor", "var", "calc");

    static HashSet<string>.AlternateLookup<ReadOnlySpan<char>> MakeSet(params string[] items)
        => new HashSet<string>(items, StringComparer.Ordinal).GetAlternateLookup<ReadOnlySpan<char>>();

    static HashSet<string>.AlternateLookup<ReadOnlySpan<char>> MakeSetIgnoreCase(params string[] items)
        => new HashSet<string>(items, StringComparer.OrdinalIgnoreCase).GetAlternateLookup<ReadOnlySpan<char>>();

    public static SyntaxLanguage DetectLanguage(string? pathOrExtension)
    {
        if (string.IsNullOrWhiteSpace(pathOrExtension)) return SyntaxLanguage.Plain;
        ReadOnlySpan<char> trimmed = pathOrExtension.AsSpan().Trim();
        int dot = trimmed.LastIndexOf('.');
        ReadOnlySpan<char> token = dot >= 0 ? trimmed[(dot + 1)..] : trimmed;
        if (token.IsEmpty) return SyntaxLanguage.Plain;

        if (token.Equals("cs", StringComparison.OrdinalIgnoreCase) || token.Equals("csharp", StringComparison.OrdinalIgnoreCase)
            || token.Equals("c#", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.CSharp;
        if (token.Equals("c", StringComparison.OrdinalIgnoreCase) || token.Equals("h", StringComparison.OrdinalIgnoreCase)
            || token.Equals("cpp", StringComparison.OrdinalIgnoreCase) || token.Equals("c++", StringComparison.OrdinalIgnoreCase)
            || token.Equals("cc", StringComparison.OrdinalIgnoreCase) || token.Equals("cxx", StringComparison.OrdinalIgnoreCase)
            || token.Equals("hpp", StringComparison.OrdinalIgnoreCase) || token.Equals("hh", StringComparison.OrdinalIgnoreCase)
            || token.Equals("hxx", StringComparison.OrdinalIgnoreCase) || token.Equals("ino", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Cpp;
        if (token.Equals("py", StringComparison.OrdinalIgnoreCase) || token.Equals("pyw", StringComparison.OrdinalIgnoreCase)
            || token.Equals("pyi", StringComparison.OrdinalIgnoreCase) || token.Equals("python", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Python;
        if (token.Equals("js", StringComparison.OrdinalIgnoreCase) || token.Equals("mjs", StringComparison.OrdinalIgnoreCase)
            || token.Equals("cjs", StringComparison.OrdinalIgnoreCase) || token.Equals("jsx", StringComparison.OrdinalIgnoreCase)
            || token.Equals("javascript", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.JavaScript;
        if (token.Equals("ts", StringComparison.OrdinalIgnoreCase) || token.Equals("mts", StringComparison.OrdinalIgnoreCase)
            || token.Equals("cts", StringComparison.OrdinalIgnoreCase) || token.Equals("tsx", StringComparison.OrdinalIgnoreCase)
            || token.Equals("typescript", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.TypeScript;
        if (token.Equals("rs", StringComparison.OrdinalIgnoreCase) || token.Equals("rust", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Rust;
        if (token.Equals("go", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Go;
        if (token.Equals("java", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Java;
        if (token.Equals("kt", StringComparison.OrdinalIgnoreCase) || token.Equals("kts", StringComparison.OrdinalIgnoreCase)
            || token.Equals("kotlin", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Kotlin;
        if (token.Equals("swift", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Swift;
        if (token.Equals("json", StringComparison.OrdinalIgnoreCase) || token.Equals("jsonc", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Json;
        if (token.Equals("xml", StringComparison.OrdinalIgnoreCase) || token.Equals("xaml", StringComparison.OrdinalIgnoreCase)
            || token.Equals("html", StringComparison.OrdinalIgnoreCase) || token.Equals("htm", StringComparison.OrdinalIgnoreCase)
            || token.Equals("csproj", StringComparison.OrdinalIgnoreCase) || token.Equals("props", StringComparison.OrdinalIgnoreCase)
            || token.Equals("targets", StringComparison.OrdinalIgnoreCase) || token.Equals("slnx", StringComparison.OrdinalIgnoreCase)
            || token.Equals("svg", StringComparison.OrdinalIgnoreCase) || token.Equals("config", StringComparison.OrdinalIgnoreCase)
            || token.Equals("vue", StringComparison.OrdinalIgnoreCase) || token.Equals("svelte", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Xml;
        if (token.Equals("css", StringComparison.OrdinalIgnoreCase) || token.Equals("scss", StringComparison.OrdinalIgnoreCase)
            || token.Equals("less", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Css;
        if (token.Equals("ps1", StringComparison.OrdinalIgnoreCase) || token.Equals("psm1", StringComparison.OrdinalIgnoreCase)
            || token.Equals("psd1", StringComparison.OrdinalIgnoreCase) || token.Equals("powershell", StringComparison.OrdinalIgnoreCase)
            || token.Equals("pwsh", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.PowerShell;
        if (token.Equals("sh", StringComparison.OrdinalIgnoreCase) || token.Equals("bash", StringComparison.OrdinalIgnoreCase)
            || token.Equals("zsh", StringComparison.OrdinalIgnoreCase) || token.Equals("shell", StringComparison.OrdinalIgnoreCase)
            || token.Equals("bat", StringComparison.OrdinalIgnoreCase) || token.Equals("cmd", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Bash;
        if (token.Equals("sql", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Sql;
        if (token.Equals("md", StringComparison.OrdinalIgnoreCase) || token.Equals("markdown", StringComparison.OrdinalIgnoreCase)) return SyntaxLanguage.Markdown;
        return SyntaxLanguage.Plain;
    }

    public static IReadOnlyList<SyntaxSpan> TokenizeLine(string line, SyntaxLanguage language, ref SyntaxLineState state)
    {
        if (string.IsNullOrEmpty(line)) return [];
        var spans = new List<SyntaxSpan>(16);
        state = TokenizeLine(line.AsSpan(), language, state, spans);
        return spans;
    }

    public static IReadOnlyList<IReadOnlyList<SyntaxSpan>> TokenizeLines(IReadOnlyList<string> lines, string? pathOrExtension)
        => TokenizeLines(lines, DetectLanguage(pathOrExtension));

    public static IReadOnlyList<IReadOnlyList<SyntaxSpan>> TokenizeLines(IReadOnlyList<string> lines, SyntaxLanguage language)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var result = new IReadOnlyList<SyntaxSpan>[lines.Count];
        var state = SyntaxLineState.Normal;
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i] ?? "";
            if (line.Length == 0)
            {
                result[i] = [];
            }
            else
            {
                var spans = new List<SyntaxSpan>(16);
                state = TokenizeLine(line.AsSpan(), language, state, spans);
                result[i] = spans;
            }
        }
        return result;
    }

    /// <summary>Tokenizes a single line into <paramref name="destination"/> (cleared first), returning the carry-over state for the next line.</summary>
    public static SyntaxLineState TokenizeLine(
        ReadOnlySpan<char> line,
        SyntaxLanguage language,
        SyntaxLineState state,
        List<SyntaxSpan> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Clear();
        if (line.IsEmpty) return state;

        if (language == SyntaxLanguage.Plain)
        {
            destination.Add(new(0, line.Length, SyntaxKind.Plain));
            return SyntaxLineState.Normal;
        }

        int fullLength = line.Length;
        ReadOnlySpan<char> scanLine = fullLength > MaxTokenizedLineLength ? line[..MaxTokenizedLineLength] : line;

        SyntaxLineState nextState = language switch
        {
            SyntaxLanguage.Python => TokenizePython(scanLine, state, destination),
            SyntaxLanguage.Json => TokenizeJson(scanLine, state, destination),
            SyntaxLanguage.Xml => TokenizeXml(scanLine, state, destination),
            SyntaxLanguage.Css => TokenizeCss(scanLine, state, destination),
            SyntaxLanguage.PowerShell => TokenizePowerShell(scanLine, state, destination),
            SyntaxLanguage.Bash => TokenizeBash(scanLine, state, destination),
            SyntaxLanguage.Sql => TokenizeSql(scanLine, state, destination),
            SyntaxLanguage.Markdown => TokenizeMarkdown(scanLine, state, destination),
            _ => TokenizeCLike(scanLine, language, state, destination)
        };

        if (fullLength > MaxTokenizedLineLength)
        {
            Emit(destination, MaxTokenizedLineLength, fullLength - MaxTokenizedLineLength, SyntaxKind.Plain);
        }
        return nextState;
    }

    static SyntaxLineState TokenizeCLike(ReadOnlySpan<char> line, SyntaxLanguage lang, SyntaxLineState state, List<SyntaxSpan> dest)
    {
        int i = 0;
        int len = line.Length;
        bool supportsNestedBlockComment = lang is SyntaxLanguage.Rust or SyntaxLanguage.Kotlin or SyntaxLanguage.Swift;

        if (state.Mode == ModeBlockComment)
        {
            int depth = Math.Max(1, (int)state.Depth);
            int end = ScanBlockComment(line, 0, supportsNestedBlockComment, ref depth);
            Emit(dest, 0, end, SyntaxKind.Comment);
            if (depth > 0) return new(ModeBlockComment, 0, (byte)Math.Min(depth, 255));
            i = end;
            state = SyntaxLineState.Normal;
        }
        else if (state.Mode == ModeMultilineString)
        {
            var (end, closed) = ContinueMultilineString(line, 0, state);
            Emit(dest, 0, end, SyntaxKind.String);
            if (!closed) return state;
            i = end;
            state = SyntaxLineState.Normal;
        }

        // Leading preprocessor check for C#, C/C++, Swift.
        if (i == 0 && lang is SyntaxLanguage.CSharp or SyntaxLanguage.Cpp or SyntaxLanguage.Swift)
        {
            int ws = SkipSpaces(line, 0);
            if (ws < len && line[ws] == '#')
            {
                if (ws > 0) Emit(dest, 0, ws, SyntaxKind.Plain);
                if (lang == SyntaxLanguage.Cpp)
                {
                    TokenizeCppPreprocessorLine(line, ws, dest);
                }
                else
                {
                    Emit(dest, ws, len - ws, SyntaxKind.Preprocessor);
                }
                return SyntaxLineState.Normal;
            }
        }

        // C# line-leading attribute line e.g. [Fact] or [GeneratedRegex(...)]
        bool lineStartsAttribute = false;
        if (i == 0 && lang == SyntaxLanguage.CSharp)
        {
            int ws = SkipSpaces(line, 0);
            if (ws + 1 < len && line[ws] == '[' && IsIdentStart(line[ws + 1]))
            {
                lineStartsAttribute = true;
            }
        }

        while (i < len)
        {
            char c = line[i];

            if (char.IsWhiteSpace(c))
            {
                int start = i;
                while (i < len && char.IsWhiteSpace(line[i])) i++;
                Emit(dest, start, i - start, SyntaxKind.Plain);
                continue;
            }

            // Line comment //
            if (c == '/' && i + 1 < len && line[i + 1] == '/')
            {
                Emit(dest, i, len - i, SyntaxKind.Comment);
                return SyntaxLineState.Normal;
            }

            // Block comment /* ... */
            if (c == '/' && i + 1 < len && line[i + 1] == '*')
            {
                int start = i;
                int depth = 1;
                i = ScanBlockComment(line, i + 2, supportsNestedBlockComment, ref depth);
                Emit(dest, start, i - start, SyntaxKind.Comment);
                if (depth > 0) return new(ModeBlockComment, 0, (byte)Math.Min(depth, 255));
                continue;
            }

            // Rust attribute #[...] or #![...]
            if (lang == SyntaxLanguage.Rust && c == '#' && ((i + 1 < len && line[i + 1] == '[') || (i + 2 < len && line[i + 1] == '!' && line[i + 2] == '[')))
            {
                int start = i;
                int close = line[i..].IndexOf(']');
                i = close >= 0 ? i + close + 1 : len;
                Emit(dest, start, i - start, SyntaxKind.Attribute);
                continue;
            }

            // C# leading attribute [AttrName...]
            if (lineStartsAttribute && c == '[')
            {
                lineStartsAttribute = false;
                int start = i;
                i++;
                while (i < len && (IsIdentPart(line[i]) || line[i] is '.' or ':')) i++;
                if (i < len && line[i] == ']') i++;
                Emit(dest, start, i - start, SyntaxKind.Attribute);
                continue;
            }

            // C# verbatim / interpolated strings: @"...", $@"...", @$"...", $"..."
            if (lang == SyntaxLanguage.CSharp && (c == '@' || c == '$'))
            {
                if (c == '@' && i + 1 < len && line[i + 1] == '"')
                {
                    int start = i;
                    var (end, closed) = ScanVerbatimDoubleString(line, i + 2);
                    Emit(dest, start, end - start, SyntaxKind.String);
                    if (!closed) return new(ModeMultilineString, StrVerbatimDouble);
                    i = end;
                    continue;
                }
                if (i + 2 < len && ((c == '$' && line[i + 1] == '@' && line[i + 2] == '"') || (c == '@' && line[i + 1] == '$' && line[i + 2] == '"')))
                {
                    int start = i;
                    var (end, closed) = ScanVerbatimDoubleString(line, i + 3);
                    Emit(dest, start, end - start, SyntaxKind.String);
                    if (!closed) return new(ModeMultilineString, StrVerbatimDouble);
                    i = end;
                    continue;
                }
                if (c == '$' && i + 1 < len && line[i + 1] == '"')
                {
                    int start = i;
                    if (i + 3 < len && line[i + 2] == '"' && line[i + 3] == '"')
                    {
                        var (end, closed) = ScanTripleQuote(line, i + 4, '"');
                        Emit(dest, start, end - start, SyntaxKind.String);
                        if (!closed) return new(ModeMultilineString, StrTripleDouble);
                        i = end;
                        continue;
                    }
                    i = ScanQuotedString(line, i + 2, '"');
                    Emit(dest, start, i - start, SyntaxKind.String);
                    continue;
                }
            }

            // Annotations / Decorators (@Override, @Component, @MainActor)
            if (c == '@' && lang is SyntaxLanguage.Java or SyntaxLanguage.Kotlin or SyntaxLanguage.Swift or SyntaxLanguage.TypeScript or SyntaxLanguage.JavaScript
                && i + 1 < len && IsIdentStart(line[i + 1]))
            {
                int start = i;
                i += 2;
                while (i < len && IsIdentPart(line[i])) i++;
                Emit(dest, start, i - start, SyntaxKind.Attribute);
                continue;
            }

            // Rust raw string r"..." / r#"..."# / br#"..."#
            if (lang == SyntaxLanguage.Rust && (c == 'r' || (c == 'b' && i + 1 < len && line[i + 1] == 'r')))
            {
                int start = i;
                int p = c == 'b' ? i + 2 : i + 1;
                int hashes = 0;
                while (p < len && line[p] == '#' && hashes < 32) { hashes++; p++; }
                if (p < len && line[p] == '"')
                {
                    var (end, closed) = ScanRustRawString(line, p + 1, hashes);
                    Emit(dest, start, end - start, SyntaxKind.String);
                    if (!closed) return new(ModeMultilineString, StrRustRaw, (byte)hashes);
                    i = end;
                    continue;
                }
            }

            // C++ raw string R"(...)"
            if (lang == SyntaxLanguage.Cpp && c == 'R' && i + 2 < len && line[i + 1] == '"' && line[i + 2] == '(')
            {
                int start = i;
                var (end, closed) = ScanCppRawString(line, i + 3);
                Emit(dest, start, end - start, SyntaxKind.String);
                if (!closed) return new(ModeMultilineString, StrCppRaw);
                i = end;
                continue;
            }

            // Triple-quoted strings """...""" (C#, Java, Kotlin, Swift)
            if (c == '"' && lang is SyntaxLanguage.CSharp or SyntaxLanguage.Java or SyntaxLanguage.Kotlin or SyntaxLanguage.Swift
                && i + 2 < len && line[i + 1] == '"' && line[i + 2] == '"')
            {
                int start = i;
                var (end, closed) = ScanTripleQuote(line, i + 3, '"');
                Emit(dest, start, end - start, SyntaxKind.String);
                if (!closed) return new(ModeMultilineString, StrTripleDouble);
                i = end;
                continue;
            }

            // Double-quoted string
            if (c == '"')
            {
                int start = i;
                i = ScanQuotedString(line, i + 1, '"');
                Emit(dest, start, i - start, SyntaxKind.String);
                continue;
            }

            // Backtick string (JS, TS, Go)
            if (c == '`' && lang is SyntaxLanguage.JavaScript or SyntaxLanguage.TypeScript or SyntaxLanguage.Go)
            {
                int start = i;
                var (end, closed) = ScanBacktickString(line, i + 1, allowEscape: lang != SyntaxLanguage.Go);
                Emit(dest, start, end - start, SyntaxKind.String);
                if (!closed) return new(ModeMultilineString, StrBacktick, lang == SyntaxLanguage.Go ? (byte)1 : (byte)0);
                i = end;
                continue;
            }

            // Single-quoted string or char literal (and Rust lifetimes 'a / 'static)
            if (c == '\'')
            {
                if (lang == SyntaxLanguage.Rust)
                {
                    int start = i;
                    if (i + 1 < len && line[i + 1] == '\\')
                    {
                        i = ScanQuotedString(line, i + 1, '\'');
                        Emit(dest, start, i - start, SyntaxKind.String);
                        continue;
                    }
                    if (i + 2 < len && line[i + 2] == '\'')
                    {
                        i += 3;
                        Emit(dest, start, 3, SyntaxKind.String);
                        continue;
                    }
                    if (i + 1 < len && IsIdentStart(line[i + 1]))
                    {
                        i += 2;
                        while (i < len && IsIdentPart(line[i])) i++;
                        Emit(dest, start, i - start, SyntaxKind.Attribute);
                        continue;
                    }
                }
                else
                {
                    int start = i;
                    i = ScanQuotedString(line, i + 1, '\'');
                    Emit(dest, start, i - start, SyntaxKind.String);
                    continue;
                }
            }

            // Number
            if (char.IsAsciiDigit(c) || (c == '.' && i + 1 < len && char.IsAsciiDigit(line[i + 1])))
            {
                int start = i;
                i = ScanNumber(line, i);
                Emit(dest, start, i - start, SyntaxKind.Number);
                continue;
            }

            // Identifier / keyword / type
            if (IsIdentStart(c))
            {
                int start = i;
                i++;
                while (i < len && IsIdentPart(line[i])) i++;
                var ident = line[start..i];

                // Rust macro invocation foo!
                if (lang == SyntaxLanguage.Rust && i < len && line[i] == '!' && (i + 1 >= len || line[i + 1] != '='))
                {
                    i++;
                    Emit(dest, start, i - start, SyntaxKind.Preprocessor);
                    continue;
                }

                var kind = ClassifyCLikeIdentifier(ident, lang);
                Emit(dest, start, i - start, kind);
                continue;
            }

            Emit(dest, i, 1, SyntaxKind.Plain);
            i++;
        }

        return SyntaxLineState.Normal;
    }

    static SyntaxKind ClassifyCLikeIdentifier(ReadOnlySpan<char> ident, SyntaxLanguage lang)
    {
        var (keywords, types) = lang switch
        {
            SyntaxLanguage.CSharp => (CSharpKeywords, CSharpTypes),
            SyntaxLanguage.Cpp => (CppKeywords, CppTypes),
            SyntaxLanguage.JavaScript or SyntaxLanguage.TypeScript => (JsTsKeywords, JsTsTypes),
            SyntaxLanguage.Rust => (RustKeywords, RustTypes),
            SyntaxLanguage.Go => (GoKeywords, GoTypes),
            SyntaxLanguage.Java => (JavaKeywords, JavaTypes),
            SyntaxLanguage.Kotlin => (KotlinKeywords, KotlinTypes),
            SyntaxLanguage.Swift => (SwiftKeywords, SwiftTypes),
            _ => (CSharpKeywords, CSharpTypes)
        };

        if (keywords.Contains(ident)) return SyntaxKind.Keyword;
        if (types.Contains(ident)) return SyntaxKind.TypeName;
        if (lang != SyntaxLanguage.Cpp && lang != SyntaxLanguage.Go && IsPascalCaseType(ident)) return SyntaxKind.TypeName;
        return SyntaxKind.Plain;
    }

    static void TokenizeCppPreprocessorLine(ReadOnlySpan<char> line, int start, List<SyntaxSpan> dest)
    {
        int len = line.Length;
        int i = start + 1;
        while (i < len && char.IsWhiteSpace(line[i])) i++;
        while (i < len && IsIdentPart(line[i])) i++;
        Emit(dest, start, i - start, SyntaxKind.Preprocessor);

        while (i < len)
        {
            char c = line[i];
            if (c == '/' && i + 1 < len && line[i + 1] == '/')
            {
                Emit(dest, i, len - i, SyntaxKind.Comment);
                return;
            }
            if (c == '"' || c == '<')
            {
                char close = c == '"' ? '"' : '>';
                int s = i;
                i++;
                while (i < len && line[i] != close) i++;
                if (i < len) i++;
                Emit(dest, s, i - s, SyntaxKind.String);
                continue;
            }
            if (char.IsAsciiDigit(c))
            {
                int s = i;
                i = ScanNumber(line, i);
                Emit(dest, s, i - s, SyntaxKind.Number);
                continue;
            }
            Emit(dest, i, 1, SyntaxKind.Preprocessor);
            i++;
        }
    }

    static SyntaxLineState TokenizePython(ReadOnlySpan<char> line, SyntaxLineState state, List<SyntaxSpan> dest)
    {
        int i = 0;
        int len = line.Length;

        if (state.Mode == ModeMultilineString)
        {
            var (end, closed) = ContinueMultilineString(line, 0, state);
            Emit(dest, 0, end, SyntaxKind.String);
            if (!closed) return state;
            i = end;
            state = SyntaxLineState.Normal;
        }

        // Decorator @name
        if (i == 0)
        {
            int ws = SkipSpaces(line, 0);
            if (ws < len && line[ws] == '@')
            {
                if (ws > 0) Emit(dest, 0, ws, SyntaxKind.Plain);
                int s = ws;
                int p = ws + 1;
                while (p < len && (IsIdentPart(line[p]) || line[p] == '.')) p++;
                Emit(dest, s, p - s, SyntaxKind.Attribute);
                i = p;
            }
        }

        while (i < len)
        {
            char c = line[i];
            if (char.IsWhiteSpace(c))
            {
                int s = i;
                while (i < len && char.IsWhiteSpace(line[i])) i++;
                Emit(dest, s, i - s, SyntaxKind.Plain);
                continue;
            }
            if (c == '#')
            {
                Emit(dest, i, len - i, SyntaxKind.Comment);
                return SyntaxLineState.Normal;
            }

            // Optional string prefixes: r, f, b, u (up to 2 chars)
            int prefixLen = PythonStringPrefixLength(line, i);
            if (prefixLen >= 0)
            {
                int start = i;
                int q = i + prefixLen;
                char quote = line[q];
                if (q + 2 < len && line[q + 1] == quote && line[q + 2] == quote)
                {
                    var (end, closed) = ScanTripleQuote(line, q + 3, quote);
                    Emit(dest, start, end - start, SyntaxKind.String);
                    if (!closed) return new(ModeMultilineString, quote == '"' ? StrTripleDouble : StrTripleSingle);
                    i = end;
                    continue;
                }
                i = ScanQuotedString(line, q + 1, quote);
                Emit(dest, start, i - start, SyntaxKind.String);
                continue;
            }

            if (char.IsAsciiDigit(c) || (c == '.' && i + 1 < len && char.IsAsciiDigit(line[i + 1])))
            {
                int s = i;
                i = ScanNumber(line, i);
                Emit(dest, s, i - s, SyntaxKind.Number);
                continue;
            }

            if (IsIdentStart(c))
            {
                int s = i;
                i++;
                while (i < len && IsIdentPart(line[i])) i++;
                var ident = line[s..i];
                var kind = PythonKeywords.Contains(ident) ? SyntaxKind.Keyword
                    : PythonTypes.Contains(ident) || IsPascalCaseType(ident) ? SyntaxKind.TypeName
                    : SyntaxKind.Plain;
                Emit(dest, s, i - s, kind);
                continue;
            }

            Emit(dest, i, 1, SyntaxKind.Plain);
            i++;
        }

        return SyntaxLineState.Normal;
    }

    static int PythonStringPrefixLength(ReadOnlySpan<char> line, int pos)
    {
        int len = line.Length;
        char c0 = line[pos];
        if (c0 is '"' or '\'') return 0;
        static bool IsPrefixChar(char ch) => ch is 'r' or 'R' or 'f' or 'F' or 'b' or 'B' or 'u' or 'U';
        if (IsPrefixChar(c0) && pos + 1 < len)
        {
            if (line[pos + 1] is '"' or '\'') return 1;
            if (IsPrefixChar(line[pos + 1]) && pos + 2 < len && line[pos + 2] is '"' or '\'') return 2;
        }
        return -1;
    }

    static SyntaxLineState TokenizeJson(ReadOnlySpan<char> line, SyntaxLineState state, List<SyntaxSpan> dest)
    {
        int i = 0;
        int len = line.Length;

        if (state.Mode == ModeBlockComment)
        {
            int depth = 1;
            int end = ScanBlockComment(line, 0, false, ref depth);
            Emit(dest, 0, end, SyntaxKind.Comment);
            if (depth > 0) return new(ModeBlockComment, 0, 1);
            i = end;
        }

        while (i < len)
        {
            char c = line[i];
            if (char.IsWhiteSpace(c))
            {
                int s = i;
                while (i < len && char.IsWhiteSpace(line[i])) i++;
                Emit(dest, s, i - s, SyntaxKind.Plain);
                continue;
            }
            if (c == '/' && i + 1 < len && line[i + 1] == '/')
            {
                Emit(dest, i, len - i, SyntaxKind.Comment);
                return SyntaxLineState.Normal;
            }
            if (c == '/' && i + 1 < len && line[i + 1] == '*')
            {
                int s = i;
                int depth = 1;
                i = ScanBlockComment(line, i + 2, false, ref depth);
                Emit(dest, s, i - s, SyntaxKind.Comment);
                if (depth > 0) return new(ModeBlockComment, 0, 1);
                continue;
            }
            if (c == '"')
            {
                int s = i;
                i = ScanQuotedString(line, i + 1, '"');
                int after = SkipSpaces(line, i);
                bool isPropertyName = after < len && line[after] == ':';
                Emit(dest, s, i - s, isPropertyName ? SyntaxKind.Attribute : SyntaxKind.String);
                continue;
            }
            if (char.IsAsciiDigit(c) || (c == '-' && i + 1 < len && char.IsAsciiDigit(line[i + 1])))
            {
                int s = i;
                if (c == '-') i++;
                i = ScanNumber(line, i);
                Emit(dest, s, i - s, SyntaxKind.Number);
                continue;
            }
            if (char.IsAsciiLetter(c))
            {
                int s = i;
                while (i < len && char.IsAsciiLetter(line[i])) i++;
                var word = line[s..i];
                bool isKw = word.Equals("true", StringComparison.Ordinal)
                    || word.Equals("false", StringComparison.Ordinal)
                    || word.Equals("null", StringComparison.Ordinal);
                Emit(dest, s, i - s, isKw ? SyntaxKind.Keyword : SyntaxKind.Plain);
                continue;
            }
            Emit(dest, i, 1, SyntaxKind.Plain);
            i++;
        }
        return SyntaxLineState.Normal;
    }

    static SyntaxLineState TokenizeXml(ReadOnlySpan<char> line, SyntaxLineState state, List<SyntaxSpan> dest)
    {
        int i = 0;
        int len = line.Length;
        bool inTag = state.Mode == ModeXmlTag;

        if (state.Mode == ModeXmlComment)
        {
            int close = line.IndexOf("-->", StringComparison.Ordinal);
            if (close < 0)
            {
                Emit(dest, 0, len, SyntaxKind.Comment);
                return state;
            }
            Emit(dest, 0, close + 3, SyntaxKind.Comment);
            i = close + 3;
            inTag = false;
        }

        while (i < len)
        {
            if (inTag)
            {
                char c = line[i];
                if (char.IsWhiteSpace(c))
                {
                    int s = i;
                    while (i < len && char.IsWhiteSpace(line[i])) i++;
                    Emit(dest, s, i - s, SyntaxKind.Plain);
                    continue;
                }
                if (c == '>' || (c == '/' && i + 1 < len && line[i + 1] == '>'))
                {
                    int step = c == '/' ? 2 : 1;
                    Emit(dest, i, step, SyntaxKind.Plain);
                    i += step;
                    inTag = false;
                    continue;
                }
                if (c is '"' or '\'')
                {
                    int s = i;
                    i++;
                    while (i < len && line[i] != c) i++;
                    if (i < len) i++;
                    Emit(dest, s, i - s, SyntaxKind.String);
                    continue;
                }
                if (IsXmlNameStart(c))
                {
                    int s = i;
                    i++;
                    while (i < len && IsXmlNamePart(line[i])) i++;
                    Emit(dest, s, i - s, SyntaxKind.Attribute);
                    continue;
                }
                Emit(dest, i, 1, SyntaxKind.Plain);
                i++;
                continue;
            }

            if (line[i] == '<')
            {
                if (line[i..].StartsWith("<!--", StringComparison.Ordinal))
                {
                    int close = line[(i + 4)..].IndexOf("-->", StringComparison.Ordinal);
                    if (close < 0)
                    {
                        Emit(dest, i, len - i, SyntaxKind.Comment);
                        return new(ModeXmlComment);
                    }
                    int end = i + 4 + close + 3;
                    Emit(dest, i, end - i, SyntaxKind.Comment);
                    i = end;
                    continue;
                }
                if (line[i..].StartsWith("<?", StringComparison.Ordinal) || line[i..].StartsWith("<!", StringComparison.Ordinal))
                {
                    int close = line[i..].IndexOf('>');
                    int end = close >= 0 ? i + close + 1 : len;
                    Emit(dest, i, end - i, SyntaxKind.Preprocessor);
                    i = end;
                    continue;
                }
                int tagStart = i;
                int p = i + 1;
                if (p < len && line[p] == '/') p++;
                if (p < len && IsXmlNameStart(line[p]))
                {
                    Emit(dest, tagStart, p - tagStart, SyntaxKind.Plain);
                    int nameStart = p;
                    p++;
                    while (p < len && IsXmlNamePart(line[p])) p++;
                    Emit(dest, nameStart, p - nameStart, SyntaxKind.Keyword);
                    i = p;
                    inTag = true;
                    continue;
                }
            }

            int plainStart = i;
            i++;
            while (i < len && line[i] != '<') i++;
            Emit(dest, plainStart, i - plainStart, SyntaxKind.Plain);
        }

        return inTag ? new(ModeXmlTag) : SyntaxLineState.Normal;
    }

    static SyntaxLineState TokenizeCss(ReadOnlySpan<char> line, SyntaxLineState state, List<SyntaxSpan> dest)
    {
        int i = 0;
        int len = line.Length;

        if (state.Mode == ModeBlockComment)
        {
            int depth = 1;
            int end = ScanBlockComment(line, 0, false, ref depth);
            Emit(dest, 0, end, SyntaxKind.Comment);
            if (depth > 0) return new(ModeBlockComment, 0, 1);
            i = end;
        }

        while (i < len)
        {
            char c = line[i];
            if (char.IsWhiteSpace(c))
            {
                int s = i;
                while (i < len && char.IsWhiteSpace(line[i])) i++;
                Emit(dest, s, i - s, SyntaxKind.Plain);
                continue;
            }
            if (c == '/' && i + 1 < len && line[i + 1] == '*')
            {
                int s = i;
                int depth = 1;
                i = ScanBlockComment(line, i + 2, false, ref depth);
                Emit(dest, s, i - s, SyntaxKind.Comment);
                if (depth > 0) return new(ModeBlockComment, 0, 1);
                continue;
            }
            if (c == '/' && i + 1 < len && line[i + 1] == '/')
            {
                Emit(dest, i, len - i, SyntaxKind.Comment);
                return SyntaxLineState.Normal;
            }
            if (c is '"' or '\'')
            {
                int s = i;
                i = ScanQuotedString(line, i + 1, c);
                Emit(dest, s, i - s, SyntaxKind.String);
                continue;
            }
            if (c == '@' && i + 1 < len && IsIdentStart(line[i + 1]))
            {
                int s = i;
                i += 2;
                while (i < len && (IsIdentPart(line[i]) || line[i] == '-')) i++;
                Emit(dest, s, i - s, SyntaxKind.Preprocessor);
                continue;
            }
            if (c == '#' && i + 1 < len && IsHexDigit(line[i + 1]))
            {
                int s = i;
                i++;
                while (i < len && IsHexDigit(line[i])) i++;
                int digits = i - s - 1;
                Emit(dest, s, i - s, digits is 3 or 4 or 6 or 8 ? SyntaxKind.Number : SyntaxKind.TypeName);
                continue;
            }
            if ((c == '.' || c == '#') && i + 1 < len && (IsIdentStart(line[i + 1]) || line[i + 1] == '-'))
            {
                int s = i;
                i += 2;
                while (i < len && (IsIdentPart(line[i]) || line[i] == '-')) i++;
                Emit(dest, s, i - s, SyntaxKind.TypeName);
                continue;
            }
            if (char.IsAsciiDigit(c))
            {
                int s = i;
                i = ScanNumber(line, i);
                while (i < len && (char.IsAsciiLetter(line[i]) || line[i] == '%')) i++;
                Emit(dest, s, i - s, SyntaxKind.Number);
                continue;
            }
            if (IsIdentStart(c) || (c == '-' && i + 1 < len && (line[i + 1] == '-' || char.IsAsciiLetter(line[i + 1]))))
            {
                int s = i;
                i++;
                while (i < len && (IsIdentPart(line[i]) || line[i] == '-')) i++;
                int after = SkipSpaces(line, i);
                var ident = line[s..i];
                var kind = after < len && line[after] == ':'
                    ? SyntaxKind.Attribute
                    : CssKeywords.Contains(ident) ? SyntaxKind.Keyword : SyntaxKind.Plain;
                Emit(dest, s, i - s, kind);
                continue;
            }
            Emit(dest, i, 1, SyntaxKind.Plain);
            i++;
        }
        return SyntaxLineState.Normal;
    }

    static SyntaxLineState TokenizePowerShell(ReadOnlySpan<char> line, SyntaxLineState state, List<SyntaxSpan> dest)
    {
        int i = 0;
        int len = line.Length;

        if (state.Mode == ModePsBlockComment)
        {
            int close = line.IndexOf("#>", StringComparison.Ordinal);
            if (close < 0)
            {
                Emit(dest, 0, len, SyntaxKind.Comment);
                return state;
            }
            Emit(dest, 0, close + 2, SyntaxKind.Comment);
            i = close + 2;
        }
        else if (state.Mode == ModeMultilineString)
        {
            char quote = state.SubMode == StrPsHereSingle ? '\'' : '"';
            if (len >= 2 && line[0] == quote && line[1] == '@')
            {
                Emit(dest, 0, 2, SyntaxKind.String);
                i = 2;
            }
            else
            {
                Emit(dest, 0, len, SyntaxKind.String);
                return state;
            }
        }

        while (i < len)
        {
            char c = line[i];
            if (char.IsWhiteSpace(c))
            {
                int s = i;
                while (i < len && char.IsWhiteSpace(line[i])) i++;
                Emit(dest, s, i - s, SyntaxKind.Plain);
                continue;
            }
            if (c == '<' && i + 1 < len && line[i + 1] == '#')
            {
                int close = line[(i + 2)..].IndexOf("#>", StringComparison.Ordinal);
                if (close < 0)
                {
                    Emit(dest, i, len - i, SyntaxKind.Comment);
                    return new(ModePsBlockComment);
                }
                int end = i + 2 + close + 2;
                Emit(dest, i, end - i, SyntaxKind.Comment);
                i = end;
                continue;
            }
            if (c == '#')
            {
                Emit(dest, i, len - i, SyntaxKind.Comment);
                return SyntaxLineState.Normal;
            }
            if (c == '@' && i + 1 < len && line[i + 1] is '"' or '\'')
            {
                char q = line[i + 1];
                int after = SkipSpaces(line, i + 2);
                if (after == len)
                {
                    Emit(dest, i, len - i, SyntaxKind.String);
                    return new(ModeMultilineString, q == '\'' ? StrPsHereSingle : StrPsHereDouble);
                }
            }
            if (c == '"')
            {
                int s = i;
                i++;
                while (i < len)
                {
                    if (line[i] == '`' && i + 1 < len) { i += 2; continue; }
                    if (line[i] == '"') { i++; break; }
                    i++;
                }
                Emit(dest, s, i - s, SyntaxKind.String);
                continue;
            }
            if (c == '\'')
            {
                int s = i;
                i++;
                while (i < len)
                {
                    if (line[i] == '\'')
                    {
                        if (i + 1 < len && line[i + 1] == '\'') { i += 2; continue; }
                        i++;
                        break;
                    }
                    i++;
                }
                Emit(dest, s, i - s, SyntaxKind.String);
                continue;
            }
            if (c == '$' && i + 1 < len && (IsIdentStart(line[i + 1]) || line[i + 1] is '{' or '?' or '^' or '$'))
            {
                int s = i;
                i++;
                if (line[i] == '{')
                {
                    int close = line[i..].IndexOf('}');
                    i = close >= 0 ? i + close + 1 : len;
                }
                else
                {
                    i++;
                    while (i < len && (IsIdentPart(line[i]) || line[i] == ':')) i++;
                }
                var varName = line[s..i];
                bool isLiteral = varName.Equals("$true", StringComparison.OrdinalIgnoreCase)
                    || varName.Equals("$false", StringComparison.OrdinalIgnoreCase)
                    || varName.Equals("$null", StringComparison.OrdinalIgnoreCase);
                Emit(dest, s, i - s, isLiteral ? SyntaxKind.Keyword : SyntaxKind.Attribute);
                continue;
            }
            if (c == '[' && i + 1 < len && IsIdentStart(line[i + 1]))
            {
                int s = i;
                int p = i + 1;
                while (p < len && (IsIdentPart(line[p]) || line[p] is '.' or '[' or ']'))
                {
                    if (line[p] == ']') { p++; break; }
                    p++;
                }
                if (p > i + 1 && line[p - 1] == ']')
                {
                    Emit(dest, s, p - s, SyntaxKind.TypeName);
                    i = p;
                    continue;
                }
            }
            if (c == '-' && i + 1 < len && char.IsAsciiLetter(line[i + 1]) && (i == 0 || char.IsWhiteSpace(line[i - 1])))
            {
                int s = i;
                i += 2;
                while (i < len && IsIdentPart(line[i])) i++;
                Emit(dest, s, i - s, SyntaxKind.Preprocessor);
                continue;
            }
            if (char.IsAsciiDigit(c))
            {
                int s = i;
                i = ScanNumber(line, i);
                Emit(dest, s, i - s, SyntaxKind.Number);
                continue;
            }
            if (IsIdentStart(c))
            {
                int s = i;
                i++;
                while (i < len && (IsIdentPart(line[i]) || line[i] == '-')) i++;
                var ident = line[s..i];
                Emit(dest, s, i - s, PowerShellKeywords.Contains(ident) ? SyntaxKind.Keyword : SyntaxKind.Plain);
                continue;
            }
            Emit(dest, i, 1, SyntaxKind.Plain);
            i++;
        }
        return SyntaxLineState.Normal;
    }

    static SyntaxLineState TokenizeBash(ReadOnlySpan<char> line, SyntaxLineState state, List<SyntaxSpan> dest)
    {
        int i = 0;
        int len = line.Length;
        if (len >= 2 && line[0] == '#' && line[1] == '!')
        {
            Emit(dest, 0, len, SyntaxKind.Preprocessor);
            return SyntaxLineState.Normal;
        }

        while (i < len)
        {
            char c = line[i];
            if (char.IsWhiteSpace(c))
            {
                int s = i;
                while (i < len && char.IsWhiteSpace(line[i])) i++;
                Emit(dest, s, i - s, SyntaxKind.Plain);
                continue;
            }
            if (c == '#')
            {
                Emit(dest, i, len - i, SyntaxKind.Comment);
                return SyntaxLineState.Normal;
            }
            if (c is '"' or '\'')
            {
                int s = i;
                i = c == '"' ? ScanQuotedString(line, i + 1, '"') : ScanUnescapedString(line, i + 1, '\'');
                Emit(dest, s, i - s, SyntaxKind.String);
                continue;
            }
            if (c == '$' && i + 1 < len)
            {
                int s = i;
                i++;
                if (line[i] == '{')
                {
                    int close = line[i..].IndexOf('}');
                    i = close >= 0 ? i + close + 1 : len;
                }
                else if (IsIdentStart(line[i]))
                {
                    while (i < len && IsIdentPart(line[i])) i++;
                }
                else
                {
                    i++;
                }
                Emit(dest, s, i - s, SyntaxKind.Attribute);
                continue;
            }
            if (char.IsAsciiDigit(c))
            {
                int s = i;
                i = ScanNumber(line, i);
                Emit(dest, s, i - s, SyntaxKind.Number);
                continue;
            }
            if (IsIdentStart(c))
            {
                int s = i;
                i++;
                while (i < len && IsIdentPart(line[i])) i++;
                var ident = line[s..i];
                Emit(dest, s, i - s, BashKeywords.Contains(ident) ? SyntaxKind.Keyword : SyntaxKind.Plain);
                continue;
            }
            Emit(dest, i, 1, SyntaxKind.Plain);
            i++;
        }
        return SyntaxLineState.Normal;
    }

    static SyntaxLineState TokenizeSql(ReadOnlySpan<char> line, SyntaxLineState state, List<SyntaxSpan> dest)
    {
        int i = 0;
        int len = line.Length;

        if (state.Mode == ModeBlockComment)
        {
            int depth = 1;
            int end = ScanBlockComment(line, 0, false, ref depth);
            Emit(dest, 0, end, SyntaxKind.Comment);
            if (depth > 0) return new(ModeBlockComment, 0, 1);
            i = end;
        }
        else if (state.Mode == ModeMultilineString && state.SubMode == StrSqlSingle)
        {
            var (end, closed) = ScanDoubledQuoteString(line, 0, '\'');
            Emit(dest, 0, end, SyntaxKind.String);
            if (!closed) return state;
            i = end;
        }

        while (i < len)
        {
            char c = line[i];
            if (char.IsWhiteSpace(c))
            {
                int s = i;
                while (i < len && char.IsWhiteSpace(line[i])) i++;
                Emit(dest, s, i - s, SyntaxKind.Plain);
                continue;
            }
            if (c == '-' && i + 1 < len && line[i + 1] == '-')
            {
                Emit(dest, i, len - i, SyntaxKind.Comment);
                return SyntaxLineState.Normal;
            }
            if (c == '/' && i + 1 < len && line[i + 1] == '*')
            {
                int s = i;
                int depth = 1;
                i = ScanBlockComment(line, i + 2, false, ref depth);
                Emit(dest, s, i - s, SyntaxKind.Comment);
                if (depth > 0) return new(ModeBlockComment, 0, 1);
                continue;
            }
            if (c == '\'')
            {
                int s = i;
                var (end, closed) = ScanDoubledQuoteString(line, i + 1, '\'');
                Emit(dest, s, end - s, SyntaxKind.String);
                if (!closed) return new(ModeMultilineString, StrSqlSingle);
                i = end;
                continue;
            }
            if (c == '"' || c == '`')
            {
                int s = i;
                i = ScanUnescapedString(line, i + 1, c);
                Emit(dest, s, i - s, SyntaxKind.Attribute);
                continue;
            }
            if (c is '@' or '$' or ':' && i + 1 < len && IsIdentStart(line[i + 1]))
            {
                int s = i;
                i += 2;
                while (i < len && IsIdentPart(line[i])) i++;
                Emit(dest, s, i - s, SyntaxKind.Attribute);
                continue;
            }
            if (char.IsAsciiDigit(c))
            {
                int s = i;
                i = ScanNumber(line, i);
                Emit(dest, s, i - s, SyntaxKind.Number);
                continue;
            }
            if (IsIdentStart(c))
            {
                int s = i;
                i++;
                while (i < len && IsIdentPart(line[i])) i++;
                var ident = line[s..i];
                var kind = SqlKeywords.Contains(ident) ? SyntaxKind.Keyword
                    : SqlTypes.Contains(ident) ? SyntaxKind.TypeName
                    : SyntaxKind.Plain;
                Emit(dest, s, i - s, kind);
                continue;
            }
            Emit(dest, i, 1, SyntaxKind.Plain);
            i++;
        }
        return SyntaxLineState.Normal;
    }

    static SyntaxLineState TokenizeMarkdown(ReadOnlySpan<char> line, SyntaxLineState state, List<SyntaxSpan> dest)
    {
        int len = line.Length;
        int ws = SkipSpaces(line, 0);

        if (state.Mode == ModeMarkdownFence)
        {
            char fenceChar = state.Depth == 1 ? '~' : '`';
            if (ws + 2 < len && line[ws] == fenceChar && line[ws + 1] == fenceChar && line[ws + 2] == fenceChar)
            {
                Emit(dest, 0, len, SyntaxKind.Preprocessor);
                return SyntaxLineState.Normal;
            }
            var innerLang = (SyntaxLanguage)state.SubMode;
            if (innerLang != SyntaxLanguage.Plain && innerLang != SyntaxLanguage.Markdown)
            {
                TokenizeLine(line, innerLang, SyntaxLineState.Normal, dest);
            }
            else
            {
                Emit(dest, 0, len, SyntaxKind.String);
            }
            return state;
        }

        // Opening code fence ```lang or ~~~lang
        if (ws + 2 < len && ((line[ws] == '`' && line[ws + 1] == '`' && line[ws + 2] == '`')
            || (line[ws] == '~' && line[ws + 1] == '~' && line[ws + 2] == '~')))
        {
            byte fenceType = line[ws] == '~' ? (byte)1 : (byte)0;
            int p = ws + 3;
            while (p < len && line[p] == line[ws]) p++;
            var langHint = line[p..].Trim();
            int space = langHint.IndexOf(' ');
            if (space >= 0) langHint = langHint[..space];
            var inner = langHint.IsEmpty ? SyntaxLanguage.Plain : DetectLanguage(langHint.ToString());
            Emit(dest, 0, len, SyntaxKind.Preprocessor);
            return new(ModeMarkdownFence, (byte)inner, fenceType);
        }

        // Heading # ...
        if (ws < len && line[ws] == '#')
        {
            int p = ws;
            while (p < len && line[p] == '#') p++;
            if (p - ws <= 6 && (p == len || line[p] == ' '))
            {
                Emit(dest, 0, len, SyntaxKind.Keyword);
                return SyntaxLineState.Normal;
            }
        }

        // Blockquote >
        if (ws < len && line[ws] == '>')
        {
            Emit(dest, 0, len, SyntaxKind.Comment);
            return SyntaxLineState.Normal;
        }

        // Horizontal rule --- / *** / ___
        var trimmed = line[ws..].TrimEnd();
        if (trimmed.Length >= 3 && (trimmed[0] is '-' or '*' or '_'))
        {
            char ruleChar = trimmed[0];
            bool allRule = true;
            for (int k = 0; k < trimmed.Length; k++)
            {
                if (trimmed[k] != ruleChar && trimmed[k] != ' ') { allRule = false; break; }
            }
            if (allRule)
            {
                Emit(dest, 0, len, SyntaxKind.Preprocessor);
                return SyntaxLineState.Normal;
            }
        }

        int i = 0;
        if (ws > 0)
        {
            Emit(dest, 0, ws, SyntaxKind.Plain);
            i = ws;
        }

        // List marker (- , * , + , 1. )
        if (i + 1 < len && line[i] is '-' or '*' or '+' && line[i + 1] == ' ')
        {
            Emit(dest, i, 2, SyntaxKind.Preprocessor);
            i += 2;
        }
        else if (i < len && char.IsAsciiDigit(line[i]))
        {
            int p = i;
            while (p < len && char.IsAsciiDigit(line[p])) p++;
            if (p + 1 < len && line[p] is '.' or ')' && line[p + 1] == ' ')
            {
                Emit(dest, i, p + 2 - i, SyntaxKind.Preprocessor);
                i = p + 2;
            }
        }

        while (i < len)
        {
            char c = line[i];
            if (c == '`')
            {
                int s = i;
                int close = line[(i + 1)..].IndexOf('`');
                if (close >= 0)
                {
                    int end = i + 1 + close + 1;
                    Emit(dest, s, end - s, SyntaxKind.String);
                    i = end;
                    continue;
                }
            }
            if (c == '*' && i + 1 < len && line[i + 1] == '*')
            {
                int close = line[(i + 2)..].IndexOf("**", StringComparison.Ordinal);
                if (close >= 0)
                {
                    int end = i + 2 + close + 2;
                    Emit(dest, i, end - i, SyntaxKind.TypeName);
                    i = end;
                    continue;
                }
            }
            if (c == '[')
            {
                int closeBracket = line[(i + 1)..].IndexOf(']');
                if (closeBracket >= 0)
                {
                    int afterBracket = i + 1 + closeBracket + 1;
                    if (afterBracket < len && line[afterBracket] == '(')
                    {
                        int closeParen = line[(afterBracket + 1)..].IndexOf(')');
                        if (closeParen >= 0)
                        {
                            Emit(dest, i, afterBracket - i, SyntaxKind.TypeName);
                            int end = afterBracket + 1 + closeParen + 1;
                            Emit(dest, afterBracket, end - afterBracket, SyntaxKind.Attribute);
                            i = end;
                            continue;
                        }
                    }
                }
            }
            Emit(dest, i, 1, SyntaxKind.Plain);
            i++;
        }

        return SyntaxLineState.Normal;
    }

    static int ScanBlockComment(ReadOnlySpan<char> line, int start, bool nested, ref int depth)
    {
        int i = start;
        int len = line.Length;
        while (i < len)
        {
            if (nested && line[i] == '/' && i + 1 < len && line[i + 1] == '*')
            {
                depth++;
                i += 2;
                continue;
            }
            if (line[i] == '*' && i + 1 < len && line[i + 1] == '/')
            {
                depth--;
                i += 2;
                if (depth <= 0) return i;
                continue;
            }
            i++;
        }
        return len;
    }

    static (int End, bool Closed) ContinueMultilineString(ReadOnlySpan<char> line, int start, SyntaxLineState state)
    {
        return state.SubMode switch
        {
            StrVerbatimDouble => ScanVerbatimDoubleString(line, start),
            StrTripleDouble => ScanTripleQuote(line, start, '"'),
            StrTripleSingle => ScanTripleQuote(line, start, '\''),
            StrBacktick => ScanBacktickString(line, start, allowEscape: state.Depth == 0),
            StrRustRaw => ScanRustRawString(line, start, state.Depth),
            StrCppRaw => ScanCppRawString(line, start),
            StrSqlSingle => ScanDoubledQuoteString(line, start, '\''),
            _ => (line.Length, true)
        };
    }

    static (int End, bool Closed) ScanVerbatimDoubleString(ReadOnlySpan<char> line, int start)
    {
        int i = start;
        int len = line.Length;
        while (i < len)
        {
            if (line[i] == '"')
            {
                if (i + 1 < len && line[i + 1] == '"') { i += 2; continue; }
                return (i + 1, true);
            }
            i++;
        }
        return (len, false);
    }

    static (int End, bool Closed) ScanDoubledQuoteString(ReadOnlySpan<char> line, int start, char quote)
    {
        int i = start;
        int len = line.Length;
        while (i < len)
        {
            if (line[i] == quote)
            {
                if (i + 1 < len && line[i + 1] == quote) { i += 2; continue; }
                return (i + 1, true);
            }
            i++;
        }
        return (len, false);
    }

    static (int End, bool Closed) ScanTripleQuote(ReadOnlySpan<char> line, int start, char quote)
    {
        int i = start;
        int len = line.Length;
        while (i < len)
        {
            if (line[i] == '\\' && i + 1 < len) { i += 2; continue; }
            if (line[i] == quote && i + 2 < len && line[i + 1] == quote && line[i + 2] == quote)
            {
                return (i + 3, true);
            }
            i++;
        }
        return (len, false);
    }

    static (int End, bool Closed) ScanBacktickString(ReadOnlySpan<char> line, int start, bool allowEscape)
    {
        int i = start;
        int len = line.Length;
        while (i < len)
        {
            if (allowEscape && line[i] == '\\' && i + 1 < len) { i += 2; continue; }
            if (line[i] == '`') return (i + 1, true);
            i++;
        }
        return (len, false);
    }

    static (int End, bool Closed) ScanRustRawString(ReadOnlySpan<char> line, int start, int hashes)
    {
        int i = start;
        int len = line.Length;
        while (i < len)
        {
            if (line[i] == '"')
            {
                int matched = 0;
                while (matched < hashes && i + 1 + matched < len && line[i + 1 + matched] == '#') matched++;
                if (matched == hashes) return (i + 1 + hashes, true);
            }
            i++;
        }
        return (len, false);
    }

    static (int End, bool Closed) ScanCppRawString(ReadOnlySpan<char> line, int start)
    {
        int close = line[start..].IndexOf(")\"", StringComparison.Ordinal);
        return close >= 0 ? (start + close + 2, true) : (line.Length, false);
    }

    static int ScanQuotedString(ReadOnlySpan<char> line, int start, char quote)
    {
        int i = start;
        int len = line.Length;
        while (i < len)
        {
            if (line[i] == '\\' && i + 1 < len) { i += 2; continue; }
            if (line[i] == quote) return i + 1;
            i++;
        }
        return len;
    }

    static int ScanUnescapedString(ReadOnlySpan<char> line, int start, char quote)
    {
        int i = start;
        int len = line.Length;
        while (i < len)
        {
            if (line[i] == quote) return i + 1;
            i++;
        }
        return len;
    }

    static int ScanNumber(ReadOnlySpan<char> line, int start)
    {
        int i = start;
        int len = line.Length;
        if (line[i] == '0' && i + 1 < len && line[i + 1] is 'x' or 'X' or 'b' or 'B' or 'o' or 'O')
        {
            i += 2;
            while (i < len && (IsHexDigit(line[i]) || line[i] == '_')) i++;
        }
        else
        {
            while (i < len && (char.IsAsciiDigit(line[i]) || line[i] == '_')) i++;
            if (i + 1 < len && line[i] == '.' && char.IsAsciiDigit(line[i + 1]))
            {
                i++;
                while (i < len && (char.IsAsciiDigit(line[i]) || line[i] == '_')) i++;
            }
            if (i < len && line[i] is 'e' or 'E')
            {
                int exp = i + 1;
                if (exp < len && line[exp] is '+' or '-') exp++;
                if (exp < len && char.IsAsciiDigit(line[exp]))
                {
                    i = exp + 1;
                    while (i < len && (char.IsAsciiDigit(line[i]) || line[i] == '_')) i++;
                }
            }
        }
        // Numeric suffix e.g. f, d, m, u, ul, i64, u32, usize, j
        while (i < len && (char.IsAsciiLetterOrDigit(line[i]) || line[i] == '_')) i++;
        return i;
    }

    static int SkipSpaces(ReadOnlySpan<char> line, int start)
    {
        int i = start;
        while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
        return i;
    }

    static bool IsIdentStart(char c) => c == '_' || char.IsLetter(c);
    static bool IsIdentPart(char c) => c == '_' || char.IsLetterOrDigit(c);
    static bool IsHexDigit(char c) => char.IsAsciiDigit(c) || c is (>= 'a' and <= 'f') or (>= 'A' and <= 'F');
    static bool IsXmlNameStart(char c) => c is '_' or ':' || char.IsLetter(c);
    static bool IsXmlNamePart(char c) => c is '_' or ':' or '-' or '.' || char.IsLetterOrDigit(c);

    static bool IsPascalCaseType(ReadOnlySpan<char> ident)
    {
        if (ident.Length < 2 || !char.IsAsciiLetterUpper(ident[0])) return false;
        for (int k = 1; k < ident.Length; k++)
        {
            if (char.IsAsciiLetterLower(ident[k])) return true;
        }
        return false;
    }

    static void Emit(List<SyntaxSpan> dest, int start, int length, SyntaxKind kind)
    {
        if (length <= 0) return;
        if (dest.Count > 0)
        {
            var prev = dest[^1];
            if (prev.Kind == kind && prev.Start + prev.Length == start)
            {
                dest[^1] = new(prev.Start, prev.Length + length, kind);
                return;
            }
        }
        dest.Add(new(start, length, kind));
    }
}
