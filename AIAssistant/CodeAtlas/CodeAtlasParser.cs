using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;

namespace AIAssistant.CodeAtlas
{
    // ═══════════════════════════════════════════════════════════════════════
    // Token & Lexer
    // ═══════════════════════════════════════════════════════════════════════

    internal enum AtlasTokenKind
    {
        Identifier,
        Number,
        String,
        OpenBrace,
        CloseBrace,
        OpenParen,
        CloseParen,
        OpenBracket,
        CloseBracket,
        Semicolon,
        Colon,
        DoubleColon,
        Dot,
        Arrow,
        Comma,
        Equals,
        FatArrow,
        Less,
        Greater,
        Directive,
        Other
    }

    internal struct AtlasToken
    {
        public AtlasTokenKind Kind;
        public string Text;
        public int Line;
        public int Column;

        public AtlasToken(AtlasTokenKind kind, string text, int line, int column)
        {
            Kind = kind;
            Text = text;
            Line = line;
            Column = column;
        }
    }

    internal static class CodeAtlasLexer
    {
        public static List<AtlasToken> Tokenize(string source, bool isCpp)
        {
            var tokens = new List<AtlasToken>(Math.Max(64, source.Length / 6));
            int len = source.Length;
            int i = 0;
            int line = 1;
            int col = 1;

            while (i < len)
            {
                char c = source[i];

                // Whitespace
                if (c == ' ' || c == '\t' || c == '\r' || c == '\f' || c == '\v')
                {
                    i++;
                    col++;
                    continue;
                }
                if (c == '\n')
                {
                    i++;
                    line++;
                    col = 1;
                    continue;
                }

                // Line comment //
                if (c == '/' && i + 1 < len && source[i + 1] == '/')
                {
                    i += 2;
                    col += 2;
                    while (i < len && source[i] != '\n')
                    {
                        i++;
                        col++;
                    }
                    continue;
                }

                // Block comment /* ... */
                if (c == '/' && i + 1 < len && source[i + 1] == '*')
                {
                    i += 2;
                    col += 2;
                    while (i + 1 < len && !(source[i] == '*' && source[i + 1] == '/'))
                    {
                        if (source[i] == '\n')
                        {
                            line++;
                            col = 1;
                        }
                        else
                        {
                            col++;
                        }
                        i++;
                    }
                    if (i + 1 < len)
                    {
                        i += 2;
                        col += 2;
                    }
                    else
                    {
                        i = len;
                    }
                    continue;
                }

                // Preprocessor directive (#include, #region, #define, etc.)
                if (c == '#')
                {
                    int startLine = line;
                    int startCol = col;
                    var sb = new StringBuilder();
                    while (i < len)
                    {
                        char dc = source[i];
                        if (dc == '\n')
                        {
                            // Line continuation in C/C++
                            if (isCpp && sb.Length > 0 && sb[sb.Length - 1] == '\\')
                            {
                                sb.Length--;
                                i++;
                                line++;
                                col = 1;
                                continue;
                            }
                            break;
                        }
                        if (dc != '\r')
                            sb.Append(dc);
                        i++;
                        col++;
                    }
                    string dirText = sb.ToString().Trim();
                    if (dirText.StartsWith("#include", StringComparison.Ordinal))
                    {
                        tokens.Add(new AtlasToken(AtlasTokenKind.Directive, dirText, startLine, startCol));
                    }
                    continue;
                }

                // C# verbatim / interpolated verbatim strings @"..." $@"..." @$"..."
                if (!isCpp && ((c == '@' && i + 1 < len && source[i + 1] == '"') ||
                               (c == '$' && i + 2 < len && source[i + 1] == '@' && source[i + 2] == '"') ||
                               (c == '@' && i + 2 < len && source[i + 1] == '$' && source[i + 2] == '"')))
                {
                    int startLine = line;
                    int startCol = col;
                    while (i < len && source[i] != '"') { i++; col++; }
                    if (i < len) { i++; col++; } // skip opening "
                    while (i < len)
                    {
                        if (source[i] == '"')
                        {
                            if (i + 1 < len && source[i + 1] == '"')
                            {
                                i += 2;
                                col += 2;
                                continue;
                            }
                            i++;
                            col++;
                            break;
                        }
                        if (source[i] == '\n') { line++; col = 1; } else { col++; }
                        i++;
                    }
                    tokens.Add(new AtlasToken(AtlasTokenKind.String, "\"\"", startLine, startCol));
                    continue;
                }

                // C# interpolated string $"..."
                if (!isCpp && c == '$' && i + 1 < len && source[i + 1] == '"')
                {
                    int startLine = line;
                    int startCol = col;
                    i += 2;
                    col += 2;
                    while (i < len && source[i] != '"')
                    {
                        if (source[i] == '\\' && i + 1 < len)
                        {
                            i += 2;
                            col += 2;
                            continue;
                        }
                        if (source[i] == '\n') { line++; col = 1; } else { col++; }
                        i++;
                    }
                    if (i < len) { i++; col++; }
                    tokens.Add(new AtlasToken(AtlasTokenKind.String, "\"\"", startLine, startCol));
                    continue;
                }

                // Standard string literal "..." or char literal '...'
                if (c == '"' || c == '\'')
                {
                    char quote = c;
                    int startLine = line;
                    int startCol = col;
                    i++;
                    col++;
                    while (i < len && source[i] != quote)
                    {
                        if (source[i] == '\\' && i + 1 < len)
                        {
                            if (source[i + 1] == '\n') { line++; col = 1; } else { col += 2; }
                            i += 2;
                            continue;
                        }
                        if (source[i] == '\n') { line++; col = 1; i++; break; }
                        i++;
                        col++;
                    }
                    if (i < len && source[i] == quote) { i++; col++; }
                    tokens.Add(new AtlasToken(AtlasTokenKind.String, "\"\"", startLine, startCol));
                    continue;
                }

                // Identifier or keyword (handle @identifier in C#)
                if (IsIdentStart(c) || (!isCpp && c == '@' && i + 1 < len && IsIdentStart(source[i + 1])))
                {
                    int start = i;
                    int startCol = col;
                    if (c == '@') { i++; col++; start = i; }
                    while (i < len && IsIdentPart(source[i]))
                    {
                        i++;
                        col++;
                    }
                    string text = source.Substring(start, i - start);
                    tokens.Add(new AtlasToken(AtlasTokenKind.Identifier, text, line, startCol));
                    continue;
                }

                // Number
                if (char.IsDigit(c))
                {
                    int start = i;
                    int startCol = col;
                    while (i < len && (char.IsLetterOrDigit(source[i]) || source[i] == '_' || source[i] == '.'))
                    {
                        i++;
                        col++;
                    }
                    tokens.Add(new AtlasToken(AtlasTokenKind.Number, source.Substring(start, i - start), line, startCol));
                    continue;
                }

                // Two-character operators
                if (i + 1 < len)
                {
                    char next = source[i + 1];
                    if (c == ':' && next == ':')
                    {
                        tokens.Add(new AtlasToken(AtlasTokenKind.DoubleColon, "::", line, col));
                        i += 2; col += 2; continue;
                    }
                    if (c == '-' && next == '>')
                    {
                        tokens.Add(new AtlasToken(AtlasTokenKind.Arrow, "->", line, col));
                        i += 2; col += 2; continue;
                    }
                    if (c == '=' && next == '>')
                    {
                        tokens.Add(new AtlasToken(AtlasTokenKind.FatArrow, "=>", line, col));
                        i += 2; col += 2; continue;
                    }
                    if ((c == '=' && next == '=') || (c == '!' && next == '=') ||
                        (c == '<' && next == '=') || (c == '>' && next == '=') ||
                        (c == '&' && next == '&') || (c == '|' && next == '|'))
                    {
                        tokens.Add(new AtlasToken(AtlasTokenKind.Other, source.Substring(i, 2), line, col));
                        i += 2; col += 2; continue;
                    }
                }

                // Single-character punctuation
                AtlasTokenKind tk = AtlasTokenKind.Other;
                switch (c)
                {
                    case '{': tk = AtlasTokenKind.OpenBrace; break;
                    case '}': tk = AtlasTokenKind.CloseBrace; break;
                    case '(': tk = AtlasTokenKind.OpenParen; break;
                    case ')': tk = AtlasTokenKind.CloseParen; break;
                    case '[': tk = AtlasTokenKind.OpenBracket; break;
                    case ']': tk = AtlasTokenKind.CloseBracket; break;
                    case ';': tk = AtlasTokenKind.Semicolon; break;
                    case ':': tk = AtlasTokenKind.Colon; break;
                    case '.': tk = AtlasTokenKind.Dot; break;
                    case ',': tk = AtlasTokenKind.Comma; break;
                    case '=': tk = AtlasTokenKind.Equals; break;
                    case '<': tk = AtlasTokenKind.Less; break;
                    case '>': tk = AtlasTokenKind.Greater; break;
                }
                tokens.Add(new AtlasToken(tk, c.ToString(), line, col));
                i++;
                col++;
            }

            return tokens;
        }

        private static bool IsIdentStart(char c)
        {
            return c == '_' || char.IsLetter(c);
        }

        private static bool IsIdentPart(char c)
        {
            return c == '_' || char.IsLetterOrDigit(c);
        }
    }

    // ═══════════════════════════════════════════════════════════════════════
    // Per-File Parsed Unit (intermediate representation before resolution)
    // ═══════════════════════════════════════════════════════════════════════

    internal sealed class ParsedCallSite
    {
        public string CallerId;
        public string ReceiverName;       // e.g. "_store", "Helper", "this", "base", null
        public string ReceiverTypeHint;   // e.g. "WarningTodoStore"
        public string CalleeName;         // e.g. "AddOrUpdate"
        public bool IsConstructorCall;
        public int ArgCount;
        public int Line;
        public int Column;
        public int Sequence;
    }

    internal sealed class ParsedVarUse
    {
        public string UserFuncId;
        public string ReceiverName;
        public string ReceiverTypeHint;
        public string VarName;
        public int Line;
        public int Column;
    }

    internal sealed class ParsedTypeMeta
    {
        public string TypeId;
        public string Name;
        public string Namespace;
        public List<string> BaseNames = new List<string>();
        public Dictionary<string, string> MemberVarTypes = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    internal sealed class ParsedFileUnit
    {
        public string FilePath;
        public string FileSymbolId;
        public string Language;
        public List<string> UsingNamespaces = new List<string>();
        public List<string> Includes = new List<string>();
        public List<AtlasSymbol> Symbols = new List<AtlasSymbol>();
        public List<AtlasRelation> DirectRelations = new List<AtlasRelation>();
        public List<ParsedTypeMeta> Types = new List<ParsedTypeMeta>();
        public List<ParsedCallSite> CallSites = new List<ParsedCallSite>();
        public List<ParsedVarUse> VarUses = new List<ParsedVarUse>();
    }

    // ═══════════════════════════════════════════════════════════════════════
    // Structural Parser (C# and C/C++)
    // ═══════════════════════════════════════════════════════════════════════

    internal static class CodeAtlasFileParser
    {
        private static readonly HashSet<string> ControlKeywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "if", "else", "for", "foreach", "while", "do", "switch", "case", "default",
            "try", "catch", "finally", "lock", "using", "return", "throw", "yield",
            "new", "delete", "sizeof", "typeof", "nameof", "checked", "unchecked",
            "fixed", "await", "stackalloc", "is", "as", "in", "out", "ref", "params",
            "static_cast", "dynamic_cast", "reinterpret_cast", "const_cast", "decltype",
            "alignof", "noexcept", "co_await", "co_return", "co_yield", "where", "when"
        };

        private static readonly HashSet<string> ModifierKeywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "public", "private", "protected", "internal", "static", "readonly", "const",
            "volatile", "virtual", "override", "abstract", "sealed", "extern", "unsafe",
            "async", "partial", "new", "inline", "explicit", "constexpr", "mutable",
            "friend", "register", "thread_local", "typename", "signed", "unsigned", "final"
        };

        private static readonly HashSet<string> PrimitiveTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "void", "bool", "byte", "sbyte", "short", "ushort", "int", "uint", "long", "ulong",
            "float", "double", "decimal", "char", "string", "object", "dynamic", "var", "auto",
            "size_t", "int8_t", "int16_t", "int32_t", "int64_t", "uint8_t", "uint16_t", "uint32_t", "uint64_t",
            "wchar_t", "char16_t", "char32_t", "nullptr_t", "intptr_t", "uintptr_t", "BOOL", "DWORD", "HRESULT"
        };

        private static readonly Regex RxInclude = new Regex(
            @"#include\s*[""<](?<inc>[^"">]+)["">]",
            RegexOptions.Compiled);

        public static bool IsCppExtension(string ext)
        {
            if (string.IsNullOrEmpty(ext)) return false;
            switch (ext.ToLowerInvariant())
            {
                case ".c":
                case ".cc":
                case ".cxx":
                case ".cpp":
                case ".c++":
                case ".h":
                case ".hh":
                case ".hxx":
                case ".hpp":
                case ".h++":
                case ".inl":
                case ".ipp":
                    return true;
                default:
                    return false;
            }
        }

        public static string DetectLanguage(string filePath)
        {
            string ext = (Path.GetExtension(filePath ?? "") ?? "").ToLowerInvariant();
            if (ext == ".cs") return "csharp";
            if (IsCppExtension(ext)) return "cpp";
            if (ext == ".java") return "java";
            return "text";
        }

        public static ParsedFileUnit ParseFile(string filePath, string sourceText)
        {
            string lang = DetectLanguage(filePath);
            bool isCpp = lang == "cpp";

            var unit = new ParsedFileUnit
            {
                FilePath = filePath,
                Language = lang,
                FileSymbolId = MakeSymbolId(AtlasSymbolKind.File, filePath)
            };

            int totalLines = CountLines(sourceText);
            var fileSym = new AtlasSymbol
            {
                Id = unit.FileSymbolId,
                UniqueName = filePath,
                Name = Path.GetFileName(filePath),
                Kind = AtlasSymbolKind.File,
                FilePath = filePath,
                StartLine = 1,
                EndLine = Math.Max(1, totalLines),
                Column = 1,
                Language = lang
            };
            unit.Symbols.Add(fileSym);

            if (string.IsNullOrWhiteSpace(sourceText))
                return unit;

            var tokens = CodeAtlasLexer.Tokenize(sourceText, isCpp);
            if (tokens.Count == 0)
                return unit;

            // Collect #include directives
            for (int t = 0; t < tokens.Count; t++)
            {
                if (tokens[t].Kind == AtlasTokenKind.Directive)
                {
                    var m = RxInclude.Match(tokens[t].Text);
                    if (m.Success)
                        unit.Includes.Add(m.Groups["inc"].Value.Trim());
                }
            }

            // Parse top-level scope
            ParseBlock(
                tokens, 0, tokens.Count,
                unit,
                isCpp,
                parentSymbolId: unit.FileSymbolId,
                currentNamespace: "",
                currentType: null);

            return unit;
        }

        private static void ParseBlock(
            List<AtlasToken> tokens,
            int startIdx,
            int endIdx,
            ParsedFileUnit unit,
            bool isCpp,
            string parentSymbolId,
            string currentNamespace,
            ParsedTypeMeta currentType)
        {
            int i = startIdx;
            while (i < endIdx)
            {
                var tok = tokens[i];

                if (tok.Kind == AtlasTokenKind.Directive || tok.Kind == AtlasTokenKind.Semicolon)
                {
                    i++;
                    continue;
                }

                // Skip C# attributes [...]
                if (!isCpp && tok.Kind == AtlasTokenKind.OpenBracket)
                {
                    int closeBr = FindMatching(tokens, i, endIdx, AtlasTokenKind.OpenBracket, AtlasTokenKind.CloseBracket);
                    i = (closeBr >= 0) ? closeBr + 1 : i + 1;
                    continue;
                }

                // Skip C++ access specifier labels: public:, private:, protected:
                if (isCpp && tok.Kind == AtlasTokenKind.Identifier &&
                    (tok.Text == "public" || tok.Text == "private" || tok.Text == "protected") &&
                    i + 1 < endIdx && tokens[i + 1].Kind == AtlasTokenKind.Colon)
                {
                    i += 2;
                    continue;
                }

                // C# using directive / C++ using namespace / C++ using Alias = ...
                if (tok.Kind == AtlasTokenKind.Identifier && tok.Text == "using")
                {
                    int semi = FindNextAtDepth0(tokens, i, endIdx, AtlasTokenKind.Semicolon);
                    if (semi > i)
                    {
                        HandleUsingStatement(tokens, i, semi, unit, isCpp, parentSymbolId, currentNamespace, currentType);
                        i = semi + 1;
                        continue;
                    }
                }

                // C++ typedef
                if (isCpp && tok.Kind == AtlasTokenKind.Identifier && tok.Text == "typedef")
                {
                    int semi = FindNextAtDepth0(tokens, i, endIdx, AtlasTokenKind.Semicolon);
                    if (semi > i)
                    {
                        HandleTypedef(tokens, i, semi, unit, parentSymbolId, currentNamespace, currentType);
                        i = semi + 1;
                        continue;
                    }
                }

                // Namespace declaration
                if (tok.Kind == AtlasTokenKind.Identifier && tok.Text == "namespace")
                {
                    int next = ParseNamespace(tokens, i, endIdx, unit, isCpp, parentSymbolId, currentNamespace);
                    if (next > i) { i = next; continue; }
                }

                // Skip template<...> in C++
                if (isCpp && tok.Kind == AtlasTokenKind.Identifier && tok.Text == "template")
                {
                    if (i + 1 < endIdx && tokens[i + 1].Kind == AtlasTokenKind.Less)
                    {
                        int closeAng = FindMatchingAngle(tokens, i + 1, endIdx);
                        if (closeAng > i) { i = closeAng + 1; continue; }
                    }
                }

                // Determine statement span up to next ';' or '{' at depth 0
                int stmtStart = i;
                int declEnd = FindStatementTerminator(tokens, stmtStart, endIdx);
                if (declEnd < 0)
                    break;

                // Check if this is a type declaration (class / struct / interface / enum)
                int typeKwIdx = FindTypeKeyword(tokens, stmtStart, declEnd);
                if (typeKwIdx >= 0 && tokens[declEnd].Kind == AtlasTokenKind.OpenBrace)
                {
                    int closeBrace = FindMatching(tokens, declEnd, endIdx, AtlasTokenKind.OpenBrace, AtlasTokenKind.CloseBrace);
                    if (closeBrace > declEnd)
                    {
                        ParseTypeDeclaration(
                            tokens, stmtStart, typeKwIdx, declEnd, closeBrace,
                            unit, isCpp, parentSymbolId, currentNamespace, currentType);
                        i = closeBrace + 1;
                        if (i < endIdx && tokens[i].Kind == AtlasTokenKind.Semicolon) i++;
                        continue;
                    }
                }

                // Check for C# delegate declaration
                if (!isCpp && ContainsKeyword(tokens, stmtStart, declEnd, "delegate") &&
                    tokens[declEnd].Kind == AtlasTokenKind.Semicolon)
                {
                    ParseDelegateDeclaration(tokens, stmtStart, declEnd, unit, parentSymbolId, currentNamespace, currentType);
                    i = declEnd + 1;
                    continue;
                }

                // Check for method/function/constructor (contains '(' at depth 0 before '{' or ';' or '=>')
                int openParen = FindFunctionParen(tokens, stmtStart, declEnd);
                if (openParen > stmtStart)
                {
                    int closeParen = FindMatching(tokens, openParen, declEnd + 1, AtlasTokenKind.OpenParen, AtlasTokenKind.CloseParen);
                    if (closeParen > openParen)
                    {
                        // Check if it's actually a field initialized with new Foo(...) rather than a method
                        bool hasEqualsBeforeParen = HasTokenBefore(tokens, stmtStart, openParen, AtlasTokenKind.Equals);
                        if (!hasEqualsBeforeParen)
                        {
                            int nextIdx = ParseFunctionDeclaration(
                                tokens, stmtStart, openParen, closeParen, declEnd, endIdx,
                                unit, isCpp, parentSymbolId, currentNamespace, currentType);
                            if (nextIdx > i) { i = nextIdx; continue; }
                        }
                    }
                }

                // Property (C# with '{' or '=>') or Field / Variable (with ';')
                if (tokens[declEnd].Kind == AtlasTokenKind.OpenBrace)
                {
                    int closeBrace = FindMatching(tokens, declEnd, endIdx, AtlasTokenKind.OpenBrace, AtlasTokenKind.CloseBrace);
                    if (closeBrace > declEnd)
                    {
                        ParsePropertyDeclaration(
                            tokens, stmtStart, declEnd, closeBrace,
                            unit, isCpp, parentSymbolId, currentNamespace, currentType);
                        i = closeBrace + 1;
                        continue;
                    }
                    else
                    {
                        i = declEnd + 1;
                        continue;
                    }
                }
                else if (tokens[declEnd].Kind == AtlasTokenKind.Semicolon)
                {
                    ParseFieldOrExpressionProperty(
                        tokens, stmtStart, declEnd,
                        unit, isCpp, parentSymbolId, currentNamespace, currentType);
                    i = declEnd + 1;
                    continue;
                }

                i = declEnd + 1;
            }
        }

        private static void HandleUsingStatement(
            List<AtlasToken> tokens,
            int start,
            int semi,
            ParsedFileUnit unit,
            bool isCpp,
            string parentSymbolId,
            string currentNamespace,
            ParsedTypeMeta currentType)
        {
            if (isCpp)
            {
                // using namespace std;
                if (start + 1 < semi && tokens[start + 1].Text == "namespace")
                {
                    var ns = ReadQualifiedName(tokens, start + 2, semi);
                    if (!string.IsNullOrEmpty(ns)) unit.UsingNamespaces.Add(ns);
                    return;
                }
                // using Alias = Target;
                if (start + 2 < semi && tokens[start + 1].Kind == AtlasTokenKind.Identifier &&
                    tokens[start + 2].Kind == AtlasTokenKind.Equals)
                {
                    string alias = tokens[start + 1].Text;
                    AddTypedefSymbol(unit, alias, tokens[start + 1].Line, tokens[start + 1].Column,
                        parentSymbolId, currentNamespace, currentType);
                }
            }
            else
            {
                // using Foo.Bar;  or  using Alias = Foo.Bar;
                int eqIdx = -1;
                for (int k = start + 1; k < semi; k++)
                {
                    if (tokens[k].Kind == AtlasTokenKind.Equals) { eqIdx = k; break; }
                }
                if (eqIdx < 0)
                {
                    int nsStart = start + 1;
                    if (nsStart < semi && tokens[nsStart].Text == "static") nsStart++;
                    string ns = ReadQualifiedName(tokens, nsStart, semi);
                    if (!string.IsNullOrEmpty(ns)) unit.UsingNamespaces.Add(ns);
                }
            }
        }

        private static void HandleTypedef(
            List<AtlasToken> tokens,
            int start,
            int semi,
            ParsedFileUnit unit,
            string parentSymbolId,
            string currentNamespace,
            ParsedTypeMeta currentType)
        {
            // Last identifier before ';' (or before '[')
            for (int k = semi - 1; k > start; k--)
            {
                if (tokens[k].Kind == AtlasTokenKind.Identifier)
                {
                    AddTypedefSymbol(unit, tokens[k].Text, tokens[k].Line, tokens[k].Column,
                        parentSymbolId, currentNamespace, currentType);
                    return;
                }
            }
        }

        private static void AddTypedefSymbol(
            ParsedFileUnit unit,
            string name,
            int line,
            int col,
            string parentSymbolId,
            string currentNamespace,
            ParsedTypeMeta currentType)
        {
            if (string.IsNullOrEmpty(name)) return;
            string encClass = currentType != null ? currentType.Name : "";
            string qname = BuildQualifiedName(currentNamespace, encClass, name);
            string id = MakeSymbolId(AtlasSymbolKind.Typedef, qname);
            var sym = new AtlasSymbol
            {
                Id = id,
                UniqueName = qname,
                Name = name,
                Kind = AtlasSymbolKind.Typedef,
                FilePath = unit.FilePath,
                StartLine = line,
                EndLine = line,
                Column = col,
                Namespace = currentNamespace,
                EnclosingClass = encClass,
                Language = unit.Language
            };
            unit.Symbols.Add(sym);
            unit.DirectRelations.Add(new AtlasRelation
            {
                SourceId = parentSymbolId,
                TargetId = id,
                Kind = AtlasRelationKind.Member
            });
        }

        private static int ParseNamespace(
            List<AtlasToken> tokens,
            int nsIdx,
            int endIdx,
            ParsedFileUnit unit,
            bool isCpp,
            string parentSymbolId,
            string currentNamespace)
        {
            int brace = FindNextAtDepth0(tokens, nsIdx + 1, endIdx, AtlasTokenKind.OpenBrace);
            int semi = FindNextAtDepth0(tokens, nsIdx + 1, endIdx, AtlasTokenKind.Semicolon);

            // C# 10 file-scoped namespace fallback (just in case analyzed code uses it!)
            if (semi >= 0 && (brace < 0 || semi < brace))
            {
                string nsName = ReadQualifiedName(tokens, nsIdx + 1, semi);
                string fullNs = string.IsNullOrEmpty(currentNamespace) ? nsName : (currentNamespace + "." + nsName);
                string nsId = RegisterNamespaceSymbol(unit, fullNs, tokens[nsIdx].Line, tokens[endIdx - 1].Line, parentSymbolId);
                ParseBlock(tokens, semi + 1, endIdx, unit, isCpp, nsId, fullNs, null);
                return endIdx;
            }

            if (brace < 0) return -1;
            int closeBrace = FindMatching(tokens, brace, endIdx, AtlasTokenKind.OpenBrace, AtlasTokenKind.CloseBrace);
            if (closeBrace < 0) return -1;

            string name = ReadQualifiedName(tokens, nsIdx + 1, brace);
            if (string.IsNullOrEmpty(name)) name = "(anonymous)";
            string combinedNs = string.IsNullOrEmpty(currentNamespace) ? name : (currentNamespace + "." + name);
            string id = RegisterNamespaceSymbol(unit, combinedNs, tokens[nsIdx].Line, tokens[closeBrace].Line, parentSymbolId);

            ParseBlock(tokens, brace + 1, closeBrace, unit, isCpp, id, combinedNs, null);
            return closeBrace + 1;
        }

        private static string RegisterNamespaceSymbol(
            ParsedFileUnit unit, string fullNs, int startLine, int endLine, string parentSymbolId)
        {
            string id = MakeSymbolId(AtlasSymbolKind.Namespace, fullNs);
            unit.Symbols.Add(new AtlasSymbol
            {
                Id = id,
                UniqueName = fullNs,
                Name = fullNs,
                Kind = AtlasSymbolKind.Namespace,
                FilePath = unit.FilePath,
                StartLine = startLine,
                EndLine = endLine,
                Column = 1,
                Namespace = fullNs,
                Language = unit.Language
            });
            unit.DirectRelations.Add(new AtlasRelation
            {
                SourceId = parentSymbolId,
                TargetId = id,
                Kind = AtlasRelationKind.Member
            });
            return id;
        }

        private static void ParseTypeDeclaration(
            List<AtlasToken> tokens,
            int stmtStart,
            int typeKwIdx,
            int openBrace,
            int closeBrace,
            ParsedFileUnit unit,
            bool isCpp,
            string parentSymbolId,
            string currentNamespace,
            ParsedTypeMeta parentType)
        {
            string kw = tokens[typeKwIdx].Text;
            AtlasSymbolKind kind = AtlasSymbolKind.Class;
            if (kw == "struct") kind = AtlasSymbolKind.Struct;
            else if (kw == "interface") kind = AtlasSymbolKind.Interface;
            else if (kw == "enum") kind = AtlasSymbolKind.Enum;

            // Find type name right after keyword (handling C++ `enum class Foo` or export macro `MY_API Foo`)
            int nameIdx = typeKwIdx + 1;
            if (isCpp && kw == "enum" && nameIdx < openBrace &&
                (tokens[nameIdx].Text == "class" || tokens[nameIdx].Text == "struct"))
            {
                nameIdx++;
            }

            // Pick last identifier before ':', '<', 'where', or '{'
            int colonIdx = -1;
            int whereIdx = -1;
            int typeNameTokenIdx = -1;
            int angleDepth = 0;
            for (int k = nameIdx; k < openBrace; k++)
            {
                var tk = tokens[k];
                if (tk.Kind == AtlasTokenKind.Less) { angleDepth++; continue; }
                if (tk.Kind == AtlasTokenKind.Greater) { if (angleDepth > 0) angleDepth--; continue; }
                if (angleDepth > 0) continue;

                if (tk.Kind == AtlasTokenKind.Colon) { colonIdx = k; break; }
                if (tk.Kind == AtlasTokenKind.Identifier && tk.Text == "where") { whereIdx = k; break; }
                if (tk.Kind == AtlasTokenKind.Identifier && tk.Text != "final")
                {
                    typeNameTokenIdx = k;
                }
            }

            if (typeNameTokenIdx < 0) return;

            string shortName = tokens[typeNameTokenIdx].Text;
            string parentClassPrefix = parentType != null ? parentType.Name : "";
            string fullClassName = string.IsNullOrEmpty(parentClassPrefix) ? shortName : (parentClassPrefix + "." + shortName);
            string qname = BuildQualifiedName(currentNamespace, parentClassPrefix, shortName);
            string typeId = MakeSymbolId(kind, qname);

            var sym = new AtlasSymbol
            {
                Id = typeId,
                UniqueName = qname,
                Name = shortName,
                Kind = kind,
                FilePath = unit.FilePath,
                StartLine = tokens[typeNameTokenIdx].Line,
                EndLine = tokens[closeBrace].Line,
                Column = tokens[typeNameTokenIdx].Column,
                Namespace = currentNamespace,
                EnclosingClass = parentClassPrefix,
                Signature = kw + " " + shortName,
                Language = unit.Language
            };
            unit.Symbols.Add(sym);
            unit.DirectRelations.Add(new AtlasRelation
            {
                SourceId = parentSymbolId,
                TargetId = typeId,
                Kind = AtlasRelationKind.Member
            });

            var typeMeta = new ParsedTypeMeta
            {
                TypeId = typeId,
                Name = fullClassName,
                Namespace = currentNamespace
            };

            // Parse base types after ':'
            if (colonIdx > 0 && kind != AtlasSymbolKind.Enum)
            {
                int baseEnd = (whereIdx > colonIdx) ? whereIdx : openBrace;
                for (int k = colonIdx + 1; k < baseEnd; k++)
                {
                    if (tokens[k].Kind == AtlasTokenKind.Identifier && tokens[k].Text == "where")
                        break;
                    if (tokens[k].Kind == AtlasTokenKind.Less)
                    {
                        int closeA = FindMatchingAngle(tokens, k, baseEnd);
                        if (closeA > k) { k = closeA; continue; }
                    }
                    if (tokens[k].Kind == AtlasTokenKind.Identifier)
                    {
                        string word = tokens[k].Text;
                        if (word == "public" || word == "private" || word == "protected" || word == "virtual")
                            continue;

                        // Consume qualified base name (e.g., Foo.IBar or ns::Base)
                        string baseName = word;
                        while (k + 2 < baseEnd &&
                               (tokens[k + 1].Kind == AtlasTokenKind.Dot || tokens[k + 1].Kind == AtlasTokenKind.DoubleColon) &&
                               tokens[k + 2].Kind == AtlasTokenKind.Identifier)
                        {
                            baseName += "." + tokens[k + 2].Text;
                            k += 2;
                        }
                        typeMeta.BaseNames.Add(baseName);
                    }
                }
            }

            unit.Types.Add(typeMeta);

            // For enum, parse enum members as Variable; for class/struct/interface, recurse
            if (kind == AtlasSymbolKind.Enum)
            {
                ParseEnumMembers(tokens, openBrace + 1, closeBrace, unit, typeId, currentNamespace, fullClassName);
            }
            else
            {
                ParseBlock(tokens, openBrace + 1, closeBrace, unit, isCpp, typeId, currentNamespace, typeMeta);
            }
        }

        private static void ParseEnumMembers(
            List<AtlasToken> tokens,
            int start,
            int end,
            ParsedFileUnit unit,
            string enumId,
            string currentNamespace,
            string enumName)
        {
            int i = start;
            while (i < end)
            {
                if (tokens[i].Kind == AtlasTokenKind.Identifier)
                {
                    string name = tokens[i].Text;
                    string qname = BuildQualifiedName(currentNamespace, enumName, name);
                    string id = MakeSymbolId(AtlasSymbolKind.Variable, qname);
                    unit.Symbols.Add(new AtlasSymbol
                    {
                        Id = id,
                        UniqueName = qname,
                        Name = name,
                        Kind = AtlasSymbolKind.Variable,
                        FilePath = unit.FilePath,
                        StartLine = tokens[i].Line,
                        EndLine = tokens[i].Line,
                        Column = tokens[i].Column,
                        Namespace = currentNamespace,
                        EnclosingClass = enumName,
                        Language = unit.Language
                    });
                    unit.DirectRelations.Add(new AtlasRelation
                    {
                        SourceId = enumId,
                        TargetId = id,
                        Kind = AtlasRelationKind.Member
                    });
                    // Skip until comma
                    while (i < end && tokens[i].Kind != AtlasTokenKind.Comma) i++;
                }
                i++;
            }
        }

        private static void ParseDelegateDeclaration(
            List<AtlasToken> tokens,
            int stmtStart,
            int semi,
            ParsedFileUnit unit,
            string parentSymbolId,
            string currentNamespace,
            ParsedTypeMeta currentType)
        {
            int openParen = FindNextAtDepth0(tokens, stmtStart, semi, AtlasTokenKind.OpenParen);
            if (openParen <= stmtStart) return;

            for (int k = openParen - 1; k >= stmtStart; k--)
            {
                if (tokens[k].Kind == AtlasTokenKind.Greater)
                {
                    int depth = 1;
                    k--;
                    while (k >= stmtStart && depth > 0)
                    {
                        if (tokens[k].Kind == AtlasTokenKind.Greater) depth++;
                        else if (tokens[k].Kind == AtlasTokenKind.Less) depth--;
                        k--;
                    }
                    k++;
                    continue;
                }
                if (tokens[k].Kind == AtlasTokenKind.Identifier)
                {
                    AddTypedefSymbol(unit, tokens[k].Text, tokens[k].Line, tokens[k].Column,
                        parentSymbolId, currentNamespace, currentType);
                    return;
                }
            }
        }

        private static int ParseFunctionDeclaration(
            List<AtlasToken> tokens,
            int stmtStart,
            int openParen,
            int closeParen,
            int declEnd,
            int blockEnd,
            ParsedFileUnit unit,
            bool isCpp,
            string parentSymbolId,
            string currentNamespace,
            ParsedTypeMeta currentType)
        {
            // Find method name (skipping generic <T> right before '(')
            int nameIdx = openParen - 1;
            if (nameIdx >= stmtStart && tokens[nameIdx].Kind == AtlasTokenKind.Greater)
            {
                int depth = 1;
                nameIdx--;
                while (nameIdx >= stmtStart && depth > 0)
                {
                    if (tokens[nameIdx].Kind == AtlasTokenKind.Greater) depth++;
                    else if (tokens[nameIdx].Kind == AtlasTokenKind.Less) depth--;
                    nameIdx--;
                }
            }
            if (nameIdx < stmtStart || tokens[nameIdx].Kind != AtlasTokenKind.Identifier)
                return -1;

            string funcName = tokens[nameIdx].Text;
            if (ControlKeywords.Contains(funcName))
                return -1;

            // Detect C++ out-of-line ClassName::MethodName or explicit interface impl IBar.MethodName
            string explicitOwner = null;
            if (nameIdx >= stmtStart + 2 &&
                (tokens[nameIdx - 1].Kind == AtlasTokenKind.DoubleColon || tokens[nameIdx - 1].Kind == AtlasTokenKind.Dot) &&
                tokens[nameIdx - 2].Kind == AtlasTokenKind.Identifier)
            {
                explicitOwner = tokens[nameIdx - 2].Text;
            }
            // Handle C++ destructor ClassName::~ClassName
            if (isCpp && nameIdx >= stmtStart + 3 && tokens[nameIdx - 1].Text == "~" &&
                tokens[nameIdx - 2].Kind == AtlasTokenKind.DoubleColon &&
                tokens[nameIdx - 3].Kind == AtlasTokenKind.Identifier)
            {
                explicitOwner = tokens[nameIdx - 3].Text;
                funcName = "~" + funcName;
            }

            // Detect modifiers
            bool isVirtual = false, isOverride = false, isStatic = false;
            for (int k = stmtStart; k < nameIdx; k++)
            {
                if (tokens[k].Kind == AtlasTokenKind.Identifier)
                {
                    string w = tokens[k].Text;
                    if (w == "virtual" || w == "abstract") isVirtual = true;
                    else if (w == "override") isOverride = true;
                    else if (w == "static") isStatic = true;
                }
            }
            // Trailing C++ override / final / = 0
            for (int k = closeParen + 1; k < declEnd; k++)
            {
                if (tokens[k].Kind == AtlasTokenKind.Identifier && tokens[k].Text == "override")
                    isOverride = true;
            }

            // Parse parameters (count + local variable type hints)
            var paramTypes = new Dictionary<string, string>(StringComparer.Ordinal);
            int paramCount = ParseParameterList(tokens, openParen + 1, closeParen, paramTypes);

            // Determine body span (block '{ ... }', expression '=> ... ;', or declaration-only ';')
            bool isDeclOnly = false;
            int bodyStart = -1;
            int bodyEnd = -1;
            int endLine = tokens[declEnd].Line;
            int nextIndex = declEnd + 1;

            if (tokens[declEnd].Kind == AtlasTokenKind.OpenBrace)
            {
                int closeBrace = FindMatching(tokens, declEnd, blockEnd, AtlasTokenKind.OpenBrace, AtlasTokenKind.CloseBrace);
                if (closeBrace < 0) return -1;
                bodyStart = declEnd + 1;
                bodyEnd = closeBrace;
                endLine = tokens[closeBrace].Line;
                nextIndex = closeBrace + 1;
            }
            else if (tokens[declEnd].Kind == AtlasTokenKind.Semicolon)
            {
                // Check for expression-bodied method: `int Foo() => Bar();`
                int fatArrow = FindNextAtDepth0(tokens, closeParen + 1, declEnd, AtlasTokenKind.FatArrow);
                if (fatArrow > closeParen)
                {
                    bodyStart = fatArrow + 1;
                    bodyEnd = declEnd;
                    isDeclOnly = false;
                }
                else
                {
                    isDeclOnly = true;
                }
                nextIndex = declEnd + 1;
            }
            else
            {
                return -1;
            }

            string encClass = currentType != null ? currentType.Name : (explicitOwner ?? "");
            string qname = BuildQualifiedName(currentNamespace, encClass, funcName);
            // Include param count suffix only if overloaded later; base ID uses qname + signature disambiguator if needed
            string funcId = MakeSymbolId(AtlasSymbolKind.Function, qname + "(" + paramCount + ")");

            string sig = BuildSignature(tokens, stmtStart, closeParen);

            var sym = new AtlasSymbol
            {
                Id = funcId,
                UniqueName = qname,
                Name = funcName,
                Kind = AtlasSymbolKind.Function,
                FilePath = unit.FilePath,
                StartLine = tokens[nameIdx].Line,
                EndLine = endLine,
                Column = tokens[nameIdx].Column,
                Namespace = currentNamespace,
                EnclosingClass = encClass,
                Signature = sig,
                ParamCount = paramCount,
                IsDeclarationOnly = isDeclOnly,
                IsVirtual = isVirtual,
                IsOverride = isOverride,
                IsStatic = isStatic,
                Language = unit.Language
            };
            unit.Symbols.Add(sym);

            if (!string.IsNullOrEmpty(parentSymbolId))
            {
                unit.DirectRelations.Add(new AtlasRelation
                {
                    SourceId = parentSymbolId,
                    TargetId = funcId,
                    Kind = AtlasRelationKind.Member
                });
            }

            // Scan function body for outgoing Calls & Variable Uses!
            if (bodyStart >= 0 && bodyEnd > bodyStart)
            {
                ScanFunctionBody(tokens, bodyStart, bodyEnd, funcId, currentType, paramTypes, unit);
            }

            return nextIndex;
        }

        private static void ParsePropertyDeclaration(
            List<AtlasToken> tokens,
            int stmtStart,
            int openBrace,
            int closeBrace,
            ParsedFileUnit unit,
            bool isCpp,
            string parentSymbolId,
            string currentNamespace,
            ParsedTypeMeta currentType)
        {
            if (isCpp) return;

            // Property name is the last identifier before '{'
            int nameIdx = -1;
            for (int k = openBrace - 1; k >= stmtStart; k--)
            {
                if (tokens[k].Kind == AtlasTokenKind.Identifier)
                {
                    nameIdx = k;
                    break;
                }
            }
            if (nameIdx <= stmtStart) return;

            string propName = tokens[nameIdx].Text;
            if (ControlKeywords.Contains(propName) || ModifierKeywords.Contains(propName))
                return;

            string propType = ExtractPrecedingTypeName(tokens, stmtStart, nameIdx);
            string encClass = currentType != null ? currentType.Name : "";
            string qname = BuildQualifiedName(currentNamespace, encClass, propName);
            string propId = MakeSymbolId(AtlasSymbolKind.Variable, qname);

            unit.Symbols.Add(new AtlasSymbol
            {
                Id = propId,
                UniqueName = qname,
                Name = propName,
                Kind = AtlasSymbolKind.Variable,
                FilePath = unit.FilePath,
                StartLine = tokens[nameIdx].Line,
                EndLine = tokens[closeBrace].Line,
                Column = tokens[nameIdx].Column,
                Namespace = currentNamespace,
                EnclosingClass = encClass,
                ReturnType = propType,
                Signature = (propType ?? "") + " " + propName,
                Language = unit.Language
            });
            unit.DirectRelations.Add(new AtlasRelation
            {
                SourceId = parentSymbolId,
                TargetId = propId,
                Kind = AtlasRelationKind.Member
            });

            if (currentType != null && !string.IsNullOrEmpty(propType))
            {
                currentType.MemberVarTypes[propName] = propType;
            }

            // If getter/setter has logic, scan it as calls/uses from this property symbol
            if (closeBrace - openBrace > 6)
            {
                ScanFunctionBody(tokens, openBrace + 1, closeBrace, propId, currentType,
                    new Dictionary<string, string>(StringComparer.Ordinal), unit);
            }
        }

        private static void ParseFieldOrExpressionProperty(
            List<AtlasToken> tokens,
            int stmtStart,
            int semi,
            ParsedFileUnit unit,
            bool isCpp,
            string parentSymbolId,
            string currentNamespace,
            ParsedTypeMeta currentType)
        {
            // Only parse fields/globals at file/namespace/type scope (ignore stray statements)
            if (semi - stmtStart < 2) return;

            int stopIdx = semi;
            int eqIdx = FindNextAtDepth0(tokens, stmtStart, semi, AtlasTokenKind.Equals);
            int fatIdx = FindNextAtDepth0(tokens, stmtStart, semi, AtlasTokenKind.FatArrow);
            if (eqIdx > stmtStart && eqIdx < stopIdx) stopIdx = eqIdx;
            if (fatIdx > stmtStart && fatIdx < stopIdx) stopIdx = fatIdx;

            // Find identifier name right before '=', '=>', or ';'
            int nameIdx = -1;
            for (int k = stopIdx - 1; k >= stmtStart; k--)
            {
                if (tokens[k].Kind == AtlasTokenKind.CloseBracket)
                {
                    // Skip array bounds `int arr[10];`
                    while (k >= stmtStart && tokens[k].Kind != AtlasTokenKind.OpenBracket) k--;
                    continue;
                }
                if (tokens[k].Kind == AtlasTokenKind.Identifier)
                {
                    nameIdx = k;
                    break;
                }
            }

            if (nameIdx <= stmtStart) return;
            string varName = tokens[nameIdx].Text;
            if (ControlKeywords.Contains(varName) || ModifierKeywords.Contains(varName))
                return;

            string varType = ExtractPrecedingTypeName(tokens, stmtStart, nameIdx);
            if (string.IsNullOrEmpty(varType)) return;

            string encClass = currentType != null ? currentType.Name : "";
            string qname = BuildQualifiedName(currentNamespace, encClass, varName);
            string varId = MakeSymbolId(AtlasSymbolKind.Variable, qname);

            bool isStatic = false;
            for (int k = stmtStart; k < nameIdx; k++)
            {
                if (tokens[k].Text == "static" || tokens[k].Text == "const") { isStatic = true; break; }
            }

            unit.Symbols.Add(new AtlasSymbol
            {
                Id = varId,
                UniqueName = qname,
                Name = varName,
                Kind = AtlasSymbolKind.Variable,
                FilePath = unit.FilePath,
                StartLine = tokens[nameIdx].Line,
                EndLine = tokens[semi].Line,
                Column = tokens[nameIdx].Column,
                Namespace = currentNamespace,
                EnclosingClass = encClass,
                ReturnType = varType,
                Signature = varType + " " + varName,
                IsStatic = isStatic,
                Language = unit.Language
            });
            unit.DirectRelations.Add(new AtlasRelation
            {
                SourceId = parentSymbolId,
                TargetId = varId,
                Kind = AtlasRelationKind.Member
            });

            if (currentType != null)
            {
                currentType.MemberVarTypes[varName] = varType;
            }

            // If expression-bodied property `public Foo Bar => GetFoo();`, scan RHS
            if (fatIdx > stmtStart && fatIdx + 1 < semi)
            {
                ScanFunctionBody(tokens, fatIdx + 1, semi, varId, currentType,
                    new Dictionary<string, string>(StringComparer.Ordinal), unit);
            }
        }

        private static void ScanFunctionBody(
            List<AtlasToken> tokens,
            int start,
            int end,
            string funcId,
            ParsedTypeMeta currentType,
            Dictionary<string, string> localVarTypes,
            ParsedFileUnit unit)
        {
            int seq = 0;

            for (int i = start; i < end; i++)
            {
                var tok = tokens[i];
                if (tok.Kind != AtlasTokenKind.Identifier)
                    continue;

                string word = tok.Text;

                // Local variable type inference:
                // Pattern 1: `var x = new TypeName(...)`
                if (word == "var" || word == "auto")
                {
                    if (i + 4 < end &&
                        tokens[i + 1].Kind == AtlasTokenKind.Identifier &&
                        tokens[i + 2].Kind == AtlasTokenKind.Equals &&
                        tokens[i + 3].Text == "new" &&
                        tokens[i + 4].Kind == AtlasTokenKind.Identifier)
                    {
                        localVarTypes[tokens[i + 1].Text] = tokens[i + 4].Text;
                    }
                    continue;
                }

                // Pattern 2: `TypeName localName` (followed by '=', ';', ',', or ')')
                if (!ControlKeywords.Contains(word) && !ModifierKeywords.Contains(word) &&
                    !PrimitiveTypes.Contains(word) && i + 1 < end)
                {
                    int nextAfterType = i + 1;
                    // Skip optional generic `<...>` or pointer `*` / `&`
                    if (nextAfterType < end && tokens[nextAfterType].Kind == AtlasTokenKind.Less)
                    {
                        int closeA = FindMatchingAngle(tokens, nextAfterType, end);
                        if (closeA > nextAfterType) nextAfterType = closeA + 1;
                    }
                    while (nextAfterType < end &&
                           (tokens[nextAfterType].Text == "*" || tokens[nextAfterType].Text == "&" || tokens[nextAfterType].Text == "?"))
                    {
                        nextAfterType++;
                    }
                    if (nextAfterType < end && tokens[nextAfterType].Kind == AtlasTokenKind.Identifier &&
                        !ControlKeywords.Contains(tokens[nextAfterType].Text))
                    {
                        if (nextAfterType + 1 < end &&
                            (tokens[nextAfterType + 1].Kind == AtlasTokenKind.Equals ||
                             tokens[nextAfterType + 1].Kind == AtlasTokenKind.Semicolon ||
                             tokens[nextAfterType + 1].Kind == AtlasTokenKind.Comma ||
                             tokens[nextAfterType + 1].Kind == AtlasTokenKind.CloseParen))
                        {
                            localVarTypes[tokens[nextAfterType].Text] = word;
                        }
                    }
                }

                // Constructor call: `new TypeName(...)`
                if (word == "new" && i + 1 < end && tokens[i + 1].Kind == AtlasTokenKind.Identifier)
                {
                    int typeIdx = i + 1;
                    string ctorType = tokens[typeIdx].Text;
                    // Walk qualified `Ns.TypeName`
                    while (typeIdx + 2 < end &&
                           (tokens[typeIdx + 1].Kind == AtlasTokenKind.Dot || tokens[typeIdx + 1].Kind == AtlasTokenKind.DoubleColon) &&
                           tokens[typeIdx + 2].Kind == AtlasTokenKind.Identifier)
                    {
                        ctorType = tokens[typeIdx + 2].Text;
                        typeIdx += 2;
                    }
                    int afterType = typeIdx + 1;
                    if (afterType < end && tokens[afterType].Kind == AtlasTokenKind.Less)
                    {
                        int closeA = FindMatchingAngle(tokens, afterType, end);
                        if (closeA > afterType) afterType = closeA + 1;
                    }
                    int argCount = (afterType < end && tokens[afterType].Kind == AtlasTokenKind.OpenParen)
                        ? CountArguments(tokens, afterType, end)
                        : 0;

                    unit.CallSites.Add(new ParsedCallSite
                    {
                        CallerId = funcId,
                        ReceiverName = ctorType,
                        ReceiverTypeHint = ctorType,
                        CalleeName = ctorType,
                        IsConstructorCall = true,
                        ArgCount = argCount,
                        Line = tokens[typeIdx].Line,
                        Column = tokens[typeIdx].Column,
                        Sequence = ++seq
                    });
                    continue;
                }

                if (ControlKeywords.Contains(word) || ModifierKeywords.Contains(word))
                    continue;

                // Check if this identifier is followed by optional `<...>` then '(' => Method Call!
                int afterName = i + 1;
                if (afterName < end && tokens[afterName].Kind == AtlasTokenKind.Less)
                {
                    int closeA = FindMatchingAngle(tokens, afterName, end);
                    if (closeA > afterName && closeA + 1 < end && tokens[closeA + 1].Kind == AtlasTokenKind.OpenParen)
                    {
                        afterName = closeA + 1;
                    }
                }

                bool isCall = afterName < end && tokens[afterName].Kind == AtlasTokenKind.OpenParen;

                // Check preceding receiver: `recv.word` / `recv->word` / `Recv::word`
                string recvName = null;
                string recvTypeHint = null;
                if (i >= start + 2 &&
                    (tokens[i - 1].Kind == AtlasTokenKind.Dot ||
                     tokens[i - 1].Kind == AtlasTokenKind.Arrow ||
                     tokens[i - 1].Kind == AtlasTokenKind.DoubleColon) &&
                    tokens[i - 2].Kind == AtlasTokenKind.Identifier)
                {
                    recvName = tokens[i - 2].Text;
                    recvTypeHint = ResolveLocalReceiverType(recvName, currentType, localVarTypes);
                }

                if (isCall)
                {
                    int argCount = CountArguments(tokens, afterName, end);
                    unit.CallSites.Add(new ParsedCallSite
                    {
                        CallerId = funcId,
                        ReceiverName = recvName,
                        ReceiverTypeHint = recvTypeHint,
                        CalleeName = word,
                        IsConstructorCall = false,
                        ArgCount = argCount,
                        Line = tok.Line,
                        Column = tok.Column,
                        Sequence = ++seq
                    });
                }
                else
                {
                    // Potential variable / field / property usage
                    if (!PrimitiveTypes.Contains(word))
                    {
                        unit.VarUses.Add(new ParsedVarUse
                        {
                            UserFuncId = funcId,
                            ReceiverName = recvName,
                            ReceiverTypeHint = recvTypeHint,
                            VarName = word,
                            Line = tok.Line,
                            Column = tok.Column
                        });
                    }
                }
            }
        }

        private static string ResolveLocalReceiverType(
            string recvName,
            ParsedTypeMeta currentType,
            Dictionary<string, string> localVarTypes)
        {
            if (string.IsNullOrEmpty(recvName)) return null;
            if (recvName == "this")
                return currentType != null ? currentType.Name : null;
            if (recvName == "base")
                return (currentType != null && currentType.BaseNames.Count > 0) ? currentType.BaseNames[0] : null;

            string t;
            if (localVarTypes != null && localVarTypes.TryGetValue(recvName, out t))
                return t;
            if (currentType != null && currentType.MemberVarTypes.TryGetValue(recvName, out t))
                return t;

            // Might already be a static class name (e.g., `Helper`, `WarningCollector`)
            return recvName;
        }

        // ─── Helper Utilities ─────────────────────────────────────────────

        private static int ParseParameterList(
            List<AtlasToken> tokens,
            int start,
            int end,
            Dictionary<string, string> paramTypes)
        {
            if (start >= end) return 0;

            int count = 0;
            int depth = 0;
            int segStart = start;
            for (int k = start; k <= end; k++)
            {
                bool atBoundary = (k == end) || (depth == 0 && tokens[k].Kind == AtlasTokenKind.Comma);
                if (!atBoundary)
                {
                    if (tokens[k].Kind == AtlasTokenKind.OpenParen || tokens[k].Kind == AtlasTokenKind.Less || tokens[k].Kind == AtlasTokenKind.OpenBracket)
                        depth++;
                    else if (tokens[k].Kind == AtlasTokenKind.CloseParen || tokens[k].Kind == AtlasTokenKind.Greater || tokens[k].Kind == AtlasTokenKind.CloseBracket)
                        depth = Math.Max(0, depth - 1);
                    continue;
                }

                if (k > segStart)
                {
                    // Skip default value `= ...`
                    int segEnd = k;
                    for (int s = segStart; s < k; s++)
                    {
                        if (tokens[s].Kind == AtlasTokenKind.Equals) { segEnd = s; break; }
                    }
                    // Parameter name is last identifier before segEnd
                    int pNameIdx = -1;
                    for (int s = segEnd - 1; s >= segStart; s--)
                    {
                        if (tokens[s].Kind == AtlasTokenKind.Identifier)
                        {
                            pNameIdx = s;
                            break;
                        }
                    }
                    if (pNameIdx >= segStart)
                    {
                        count++;
                        string pType = ExtractPrecedingTypeName(tokens, segStart, pNameIdx);
                        if (!string.IsNullOrEmpty(pType))
                            paramTypes[tokens[pNameIdx].Text] = pType;
                    }
                }
                segStart = k + 1;
            }
            return count;
        }

        private static string ExtractPrecedingTypeName(List<AtlasToken> tokens, int start, int nameIdx)
        {
            int k = nameIdx - 1;
            while (k >= start)
            {
                var tk = tokens[k];
                if (tk.Kind == AtlasTokenKind.CloseBracket)
                {
                    while (k >= start && tokens[k].Kind != AtlasTokenKind.OpenBracket) k--;
                    k--;
                    continue;
                }
                if (tk.Kind == AtlasTokenKind.Greater)
                {
                    int d = 1;
                    k--;
                    while (k >= start && d > 0)
                    {
                        if (tokens[k].Kind == AtlasTokenKind.Greater) d++;
                        else if (tokens[k].Kind == AtlasTokenKind.Less) d--;
                        k--;
                    }
                    continue;
                }
                if (tk.Text == "*" || tk.Text == "&" || tk.Text == "?" || tk.Kind == AtlasTokenKind.Other)
                {
                    k--;
                    continue;
                }
                if (tk.Kind == AtlasTokenKind.Identifier)
                {
                    if (ModifierKeywords.Contains(tk.Text) || tk.Text == "ref" || tk.Text == "out" || tk.Text == "in" || tk.Text == "params")
                    {
                        k--;
                        continue;
                    }
                    return tk.Text;
                }
                break;
            }
            return null;
        }

        private static string BuildSignature(List<AtlasToken> tokens, int start, int closeParen)
        {
            var sb = new StringBuilder();
            int limit = Math.Min(closeParen, start + 30);
            for (int k = start; k <= limit; k++)
            {
                if (sb.Length > 0 &&
                    tokens[k].Kind != AtlasTokenKind.OpenParen &&
                    tokens[k].Kind != AtlasTokenKind.CloseParen &&
                    tokens[k].Kind != AtlasTokenKind.Comma &&
                    tokens[k].Kind != AtlasTokenKind.Dot &&
                    tokens[k].Kind != AtlasTokenKind.DoubleColon &&
                    tokens[k - 1].Kind != AtlasTokenKind.OpenParen &&
                    tokens[k - 1].Kind != AtlasTokenKind.Dot &&
                    tokens[k - 1].Kind != AtlasTokenKind.DoubleColon)
                {
                    sb.Append(' ');
                }
                sb.Append(tokens[k].Text);
            }
            if (limit < closeParen) sb.Append("...)");
            return sb.ToString();
        }

        private static int CountArguments(List<AtlasToken> tokens, int openParen, int limit)
        {
            int closeParen = FindMatching(tokens, openParen, limit, AtlasTokenKind.OpenParen, AtlasTokenKind.CloseParen);
            if (closeParen <= openParen + 1) return 0;

            int count = 1;
            int depth = 0;
            for (int k = openParen + 1; k < closeParen; k++)
            {
                var tk = tokens[k].Kind;
                if (tk == AtlasTokenKind.OpenParen || tk == AtlasTokenKind.OpenBracket || tk == AtlasTokenKind.OpenBrace)
                    depth++;
                else if (tk == AtlasTokenKind.CloseParen || tk == AtlasTokenKind.CloseBracket || tk == AtlasTokenKind.CloseBrace)
                    depth = Math.Max(0, depth - 1);
                else if (tk == AtlasTokenKind.Comma && depth == 0)
                    count++;
            }
            return count;
        }

        private static int FindStatementTerminator(List<AtlasToken> tokens, int start, int end)
        {
            int paren = 0, bracket = 0;
            for (int k = start; k < end; k++)
            {
                var tk = tokens[k].Kind;
                if (tk == AtlasTokenKind.OpenParen) paren++;
                else if (tk == AtlasTokenKind.CloseParen) paren = Math.Max(0, paren - 1);
                else if (tk == AtlasTokenKind.OpenBracket) bracket++;
                else if (tk == AtlasTokenKind.CloseBracket) bracket = Math.Max(0, bracket - 1);
                else if (paren == 0 && bracket == 0 && (tk == AtlasTokenKind.Semicolon || tk == AtlasTokenKind.OpenBrace))
                    return k;
            }
            return -1;
        }

        private static int FindTypeKeyword(List<AtlasToken> tokens, int start, int end)
        {
            int paren = 0, bracket = 0;
            for (int k = start; k < end; k++)
            {
                var tk = tokens[k];
                if (tk.Kind == AtlasTokenKind.OpenParen) paren++;
                else if (tk.Kind == AtlasTokenKind.CloseParen) paren = Math.Max(0, paren - 1);
                else if (tk.Kind == AtlasTokenKind.OpenBracket) bracket++;
                else if (tk.Kind == AtlasTokenKind.CloseBracket) bracket = Math.Max(0, bracket - 1);
                else if (paren == 0 && bracket == 0 && tk.Kind == AtlasTokenKind.Identifier)
                {
                    if (tk.Text == "class" || tk.Text == "struct" || tk.Text == "interface" || tk.Text == "enum")
                        return k;
                }
            }
            return -1;
        }

        private static bool ContainsKeyword(List<AtlasToken> tokens, int start, int end, string kw)
        {
            for (int k = start; k < end; k++)
            {
                if (tokens[k].Kind == AtlasTokenKind.Identifier && tokens[k].Text == kw)
                    return true;
            }
            return false;
        }

        private static bool HasTokenBefore(List<AtlasToken> tokens, int start, int end, AtlasTokenKind kind)
        {
            for (int k = start; k < end; k++)
            {
                if (tokens[k].Kind == kind) return true;
            }
            return false;
        }

        private static int FindFunctionParen(List<AtlasToken> tokens, int start, int end)
        {
            int bracket = 0;
            for (int k = start; k < end; k++)
            {
                var tk = tokens[k].Kind;
                if (tk == AtlasTokenKind.OpenBracket) bracket++;
                else if (tk == AtlasTokenKind.CloseBracket) bracket = Math.Max(0, bracket - 1);
                else if (bracket == 0 && tk == AtlasTokenKind.OpenParen) return k;
                else if (bracket == 0 && (tk == AtlasTokenKind.Equals || tk == AtlasTokenKind.FatArrow)) return -1;
            }
            return -1;
        }

        private static int FindNextAtDepth0(List<AtlasToken> tokens, int start, int end, AtlasTokenKind target)
        {
            int paren = 0, bracket = 0, brace = 0;
            for (int k = start; k < end; k++)
            {
                var tk = tokens[k].Kind;
                if (paren == 0 && bracket == 0 && brace == 0 && tk == target)
                    return k;
                if (tk == AtlasTokenKind.OpenParen) paren++;
                else if (tk == AtlasTokenKind.CloseParen) paren = Math.Max(0, paren - 1);
                else if (tk == AtlasTokenKind.OpenBracket) bracket++;
                else if (tk == AtlasTokenKind.CloseBracket) bracket = Math.Max(0, bracket - 1);
                else if (tk == AtlasTokenKind.OpenBrace) brace++;
                else if (tk == AtlasTokenKind.CloseBrace) brace = Math.Max(0, brace - 1);
            }
            return -1;
        }

        private static int FindMatching(List<AtlasToken> tokens, int openIdx, int endIdx, AtlasTokenKind openKind, AtlasTokenKind closeKind)
        {
            int depth = 0;
            for (int k = openIdx; k < endIdx; k++)
            {
                if (tokens[k].Kind == openKind) depth++;
                else if (tokens[k].Kind == closeKind)
                {
                    depth--;
                    if (depth == 0) return k;
                }
            }
            return -1;
        }

        private static int FindMatchingAngle(List<AtlasToken> tokens, int openIdx, int endIdx)
        {
            int depth = 0;
            int maxScan = Math.Min(endIdx, openIdx + 40);
            for (int k = openIdx; k < maxScan; k++)
            {
                var tk = tokens[k].Kind;
                if (tk == AtlasTokenKind.Semicolon || tk == AtlasTokenKind.OpenBrace || tk == AtlasTokenKind.CloseBrace)
                    return -1;
                if (tk == AtlasTokenKind.Less) depth++;
                else if (tk == AtlasTokenKind.Greater)
                {
                    depth--;
                    if (depth == 0) return k;
                }
            }
            return -1;
        }

        private static string ReadQualifiedName(List<AtlasToken> tokens, int start, int end)
        {
            var sb = new StringBuilder();
            for (int k = start; k < end; k++)
            {
                if (tokens[k].Kind == AtlasTokenKind.Identifier)
                {
                    if (sb.Length > 0) sb.Append('.');
                    sb.Append(tokens[k].Text);
                }
            }
            return sb.ToString();
        }

        internal static string BuildQualifiedName(string ns, string cls, string name)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(ns)) sb.Append(ns);
            if (!string.IsNullOrEmpty(cls))
            {
                if (sb.Length > 0) sb.Append('.');
                sb.Append(cls);
            }
            if (!string.IsNullOrEmpty(name))
            {
                if (sb.Length > 0) sb.Append('.');
                sb.Append(name);
            }
            return sb.ToString();
        }

        internal static string MakeSymbolId(AtlasSymbolKind kind, string key)
        {
            return ((int)kind) + ":" + (key ?? "");
        }

        private static int CountLines(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int lines = 1;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n') lines++;
            }
            return lines;
        }
    }

    // ═══════════════════════════════════════════════════════════════════════
    // CodeAtlasIndex — Full Solution Indexer, Cross-File Resolver & Search
    // ═══════════════════════════════════════════════════════════════════════

    public sealed class CodeAtlasIndex
    {
        public static readonly string[] DefaultExtensions = new string[]
        {
            ".cs", ".cpp", ".cc", ".cxx", ".c", ".h", ".hpp", ".hxx", ".inl"
        };

        public static readonly string[] DefaultIgnoredDirectories = new string[]
        {
            "bin", "obj", ".git", ".vs", ".codeatlas", "node_modules", "packages", "Debug", "Release", "x64", "x86"
        };

        private readonly object _sync = new object();

        private readonly Dictionary<string, AtlasSymbol> _symbolsById = new Dictionary<string, AtlasSymbol>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<AtlasSymbol>> _symbolsByShortName = new Dictionary<string, List<AtlasSymbol>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<AtlasSymbol>> _symbolsByFile = new Dictionary<string, List<AtlasSymbol>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ParsedFileUnit> _parsedUnitsByFile = new Dictionary<string, ParsedFileUnit>(StringComparer.OrdinalIgnoreCase);

        // Directed adjacency lists: SourceId -> outgoing relations, TargetId -> incoming relations
        private readonly Dictionary<string, List<AtlasRelation>> _outgoing = new Dictionary<string, List<AtlasRelation>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<AtlasRelation>> _incoming = new Dictionary<string, List<AtlasRelation>>(StringComparer.Ordinal);
        private readonly List<AtlasRelation> _allRelations = new List<AtlasRelation>();

        // Project dependency edges preserved across incremental single-file re-indexes
        private readonly List<AtlasSymbol> _projectSymbols = new List<AtlasSymbol>();
        private readonly List<AtlasRelation> _projectRelations = new List<AtlasRelation>();
        private readonly Dictionary<string, string> _fileToProjectId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string RootDirectory { get; private set; }
        public AtlasIndexStats Stats { get; private set; } = new AtlasIndexStats();

        public bool IsEmpty
        {
            get { lock (_sync) { return _symbolsById.Count == 0; } }
        }

        // ─── Full Directory / Solution Indexing ───────────────────────────

        public AtlasIndexStats BuildFromDirectory(
            string rootDirectory,
            IEnumerable<string> extensions = null,
            IEnumerable<string> ignoredDirectories = null,
            IEnumerable<string> explicitFileList = null,
            Action<string> progressCallback = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            var sw = Stopwatch.StartNew();
            RootDirectory = rootDirectory;

            var extSet = new HashSet<string>(
                (extensions != null && extensions.Any() ? extensions : DefaultExtensions)
                    .Select(e => e.StartsWith(".") ? e.ToLowerInvariant() : "." + e.ToLowerInvariant()),
                StringComparer.OrdinalIgnoreCase);

            var ignoreSet = new HashSet<string>(
                ignoredDirectories != null && ignoredDirectories.Any() ? ignoredDirectories : DefaultIgnoredDirectories,
                StringComparer.OrdinalIgnoreCase);

            List<string> sourceFiles;
            if (explicitFileList != null)
            {
                sourceFiles = explicitFileList
                    .Where(f => !string.IsNullOrEmpty(f) && File.Exists(f))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            else
            {
                sourceFiles = EnumerateSourceFiles(rootDirectory, extSet, ignoreSet);
            }

            // 1. Parse project files (.csproj / .vcxproj) for project dependency graph
            var projSymbols = new List<AtlasSymbol>();
            var projRelations = new List<AtlasRelation>();
            var fileToProj = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(rootDirectory) && Directory.Exists(rootDirectory))
            {
                DiscoverProjects(rootDirectory, ignoreSet, projSymbols, projRelations, fileToProj);
            }

            // 2. Parse each source file locally
            var parsedUnits = new Dictionary<string, ParsedFileUnit>(StringComparer.OrdinalIgnoreCase);
            int idx = 0;
            foreach (var file in sourceFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                idx++;
                if (progressCallback != null && (idx == 1 || idx % 20 == 0 || idx == sourceFiles.Count))
                {
                    progressCallback("Indexing " + idx + "/" + sourceFiles.Count + ": " + Path.GetFileName(file));
                }

                try
                {
                    string text = File.ReadAllText(file, Encoding.UTF8);
                    var unit = CodeAtlasFileParser.ParseFile(file, text);
                    parsedUnits[file] = unit;
                }
                catch
                {
                    // Skip unreadable/binary files gracefully
                }
            }

            lock (_sync)
            {
                _projectSymbols.Clear();
                _projectSymbols.AddRange(projSymbols);
                _projectRelations.Clear();
                _projectRelations.AddRange(projRelations);
                _fileToProjectId.Clear();
                foreach (var kv in fileToProj) _fileToProjectId[kv.Key] = kv.Value;

                _parsedUnitsByFile.Clear();
                foreach (var kv in parsedUnits) _parsedUnitsByFile[kv.Key] = kv.Value;

                RebuildIndexFromUnitsLocked();
            }

            sw.Stop();
            var stats = ComputeStats(sw.ElapsedMilliseconds);
            Stats = stats;
            return stats;
        }

        /// <summary>
        /// Incremental single-file re-index (typically completes in &lt;10 ms on file save).
        /// </summary>
        public AtlasIndexStats ReindexSingleFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                return Stats;

            var sw = Stopwatch.StartNew();
            string text;
            try
            {
                text = File.ReadAllText(filePath, Encoding.UTF8);
            }
            catch
            {
                return Stats;
            }

            var unit = CodeAtlasFileParser.ParseFile(filePath, text);
            lock (_sync)
            {
                _parsedUnitsByFile[filePath] = unit;
                RebuildIndexFromUnitsLocked();
            }
            sw.Stop();
            Stats = ComputeStats(sw.ElapsedMilliseconds);
            return Stats;
        }

        // ─── Cross-File Semantic Resolution ───────────────────────────────

        private void RebuildIndexFromUnitsLocked()
        {
            _symbolsById.Clear();
            _symbolsByShortName.Clear();
            _symbolsByFile.Clear();
            _outgoing.Clear();
            _incoming.Clear();
            _allRelations.Clear();

            var relationKeys = new HashSet<string>(StringComparer.Ordinal);

            // 1. Register Projects & Directory hierarchy
            foreach (var ps in _projectSymbols)
            {
                RegisterSymbolLocked(ps);
            }
            foreach (var pr in _projectRelations)
            {
                AddRelationLocked(pr, relationKeys);
            }

            var dirSymbols = new Dictionary<string, AtlasSymbol>(StringComparer.OrdinalIgnoreCase);

            // 2. Register all parsed symbols (merging C++ header declarations with .cpp definitions!)
            var allTypes = new Dictionary<string, ParsedTypeMeta>(StringComparer.Ordinal);
            var typesByShort = new Dictionary<string, List<ParsedTypeMeta>>(StringComparer.OrdinalIgnoreCase);
            var methodsByOwnerAndName = new Dictionary<string, List<AtlasSymbol>>(StringComparer.OrdinalIgnoreCase);
            var varsByOwnerAndName = new Dictionary<string, List<AtlasSymbol>>(StringComparer.OrdinalIgnoreCase);
            var filesByFileName = new Dictionary<string, List<AtlasSymbol>>(StringComparer.OrdinalIgnoreCase);

            foreach (var unit in _parsedUnitsByFile.Values)
            {
                // Directory containment
                string dirPath = Path.GetDirectoryName(unit.FilePath);
                if (!string.IsNullOrEmpty(dirPath))
                {
                    AtlasSymbol dirSym;
                    if (!dirSymbols.TryGetValue(dirPath, out dirSym))
                    {
                        dirSym = new AtlasSymbol
                        {
                            Id = CodeAtlasFileParser.MakeSymbolId(AtlasSymbolKind.Directory, dirPath),
                            UniqueName = dirPath,
                            Name = Path.GetFileName(dirPath),
                            Kind = AtlasSymbolKind.Directory,
                            FilePath = dirPath,
                            StartLine = 1,
                            EndLine = 1
                        };
                        dirSymbols[dirPath] = dirSym;
                        RegisterSymbolLocked(dirSym);

                        string projId;
                        if (FindOwningProjectIdLocked(unit.FilePath, out projId))
                        {
                            AddRelationLocked(new AtlasRelation
                            {
                                SourceId = projId,
                                TargetId = dirSym.Id,
                                Kind = AtlasRelationKind.Member
                            }, relationKeys);
                        }
                    }

                    AddRelationLocked(new AtlasRelation
                    {
                        SourceId = dirSym.Id,
                        TargetId = unit.FileSymbolId,
                        Kind = AtlasRelationKind.Member
                    }, relationKeys);
                }

                // Register symbols from this file
                foreach (var sym in unit.Symbols)
                {
                    AtlasSymbol existing;
                    if (_symbolsById.TryGetValue(sym.Id, out existing))
                    {
                        // Always merge virtual/override flags regardless of .h vs .cpp parse order
                        existing.IsVirtual |= sym.IsVirtual;
                        existing.IsOverride |= sym.IsOverride;

                        // Prefer implementation (.cpp / non-declaration) over header declaration!
                        if (existing.IsDeclarationOnly && !sym.IsDeclarationOnly)
                        {
                            existing.FilePath = sym.FilePath;
                            existing.StartLine = sym.StartLine;
                            existing.EndLine = sym.EndLine;
                            existing.Column = sym.Column;
                            existing.IsDeclarationOnly = false;
                            if (!string.IsNullOrEmpty(sym.Signature))
                                existing.Signature = sym.Signature;
                        }
                        else if (sym.LineCount > existing.LineCount && existing.Kind == AtlasSymbolKind.Class)
                        {
                            // Partial class: keep the larger primary definition location
                            existing.FilePath = sym.FilePath;
                            existing.StartLine = sym.StartLine;
                            existing.EndLine = sym.EndLine;
                        }

                        if (!string.IsNullOrEmpty(sym.FilePath))
                        {
                            AddToMultiMap(_symbolsByFile, sym.FilePath, existing);
                        }
                    }
                    else
                    {
                        RegisterSymbolLocked(sym);
                    }

                    if (sym.Kind == AtlasSymbolKind.File)
                    {
                        AddToMultiMap(filesByFileName, sym.Name, _symbolsById[sym.Id]);
                    }
                    else if (sym.Kind == AtlasSymbolKind.Function)
                    {
                        string ownerKey = (sym.EnclosingClass ?? "") + "." + sym.Name;
                        AddToMultiMap(methodsByOwnerAndName, ownerKey, _symbolsById[sym.Id]);
                    }
                    else if (sym.Kind == AtlasSymbolKind.Variable)
                    {
                        string ownerKey = (sym.EnclosingClass ?? "") + "." + sym.Name;
                        AddToMultiMap(varsByOwnerAndName, ownerKey, _symbolsById[sym.Id]);
                    }
                }

                // Register direct membership relations
                foreach (var rel in unit.DirectRelations)
                {
                    AddRelationLocked(rel, relationKeys);
                }

                // Merge type metadata (handles partial classes across multiple files!)
                foreach (var tm in unit.Types)
                {
                    ParsedTypeMeta existingMeta;
                    if (allTypes.TryGetValue(tm.TypeId, out existingMeta))
                    {
                        foreach (var bn in tm.BaseNames)
                            if (!existingMeta.BaseNames.Contains(bn)) existingMeta.BaseNames.Add(bn);
                        foreach (var mv in tm.MemberVarTypes)
                            existingMeta.MemberVarTypes[mv.Key] = mv.Value;
                    }
                    else
                    {
                        var copy = new ParsedTypeMeta
                        {
                            TypeId = tm.TypeId,
                            Name = tm.Name,
                            Namespace = tm.Namespace
                        };
                        copy.BaseNames.AddRange(tm.BaseNames);
                        foreach (var mv in tm.MemberVarTypes) copy.MemberVarTypes[mv.Key] = mv.Value;
                        allTypes[tm.TypeId] = copy;
                        AddToMultiMap(typesByShort, GetShortTypeName(tm.Name), copy);
                    }
                }
            }

            // 3. Resolve Inheritance (Base -> Derived)
            var baseTypeIdsByDerived = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var tm in allTypes.Values)
            {
                foreach (var baseName in tm.BaseNames)
                {
                    string baseShort = GetShortTypeName(baseName);
                    ParsedTypeMeta baseMeta = ResolveTypeMeta(baseName, baseShort, tm.Namespace, typesByShort);
                    if (baseMeta != null && baseMeta.TypeId != tm.TypeId)
                    {
                        AddRelationLocked(new AtlasRelation
                        {
                            SourceId = baseMeta.TypeId,
                            TargetId = tm.TypeId,
                            Kind = AtlasRelationKind.Inherit
                        }, relationKeys);

                        AddToMultiMap(baseTypeIdsByDerived, tm.TypeId, baseMeta.TypeId);
                    }
                }
            }

            // 4. Resolve Overrides (BaseMethod -> DerivedMethod) — strictly preventing self-loops!
            foreach (var tm in allTypes.Values)
            {
                var ancestorIds = CollectAllAncestors(tm.TypeId, baseTypeIdsByDerived);
                if (ancestorIds.Count == 0) continue;

                // Find methods belonging to this derived type
                var derivedMethods = GetMemberFunctionsOfTypeLocked(tm.TypeId);
                foreach (var dm in derivedMethods)
                {
                    foreach (var ancId in ancestorIds)
                    {
                        AtlasSymbol ancSym;
                        if (!_symbolsById.TryGetValue(ancId, out ancSym)) continue;

                        string key = ancSym.Name + "." + dm.Name;
                        List<AtlasSymbol> baseCandidates;
                        if (!methodsByOwnerAndName.TryGetValue(key, out baseCandidates)) continue;

                        foreach (var bm in baseCandidates)
                        {
                            if (bm.Id == dm.Id) continue; // Guard against original CodeAtlas self-loop bug!
                            bool compatible = dm.IsOverride || bm.IsVirtual || ancSym.Kind == AtlasSymbolKind.Interface || dm.ParamCount == bm.ParamCount;
                            if (compatible)
                            {
                                AddRelationLocked(new AtlasRelation
                                {
                                    SourceId = bm.Id,
                                    TargetId = dm.Id,
                                    Kind = AtlasRelationKind.Override
                                }, relationKeys);
                            }
                        }
                    }
                }
            }

            // 5. Resolve Includes, Calls (with CallOrder), and Variable Usages
            foreach (var unit in _parsedUnitsByFile.Values)
            {
                // #include edges
                foreach (var inc in unit.Includes)
                {
                    string incFileName = Path.GetFileName(inc.Replace('/', Path.DirectorySeparatorChar));
                    List<AtlasSymbol> targets;
                    if (filesByFileName.TryGetValue(incFileName, out targets))
                    {
                        foreach (var tf in targets)
                        {
                            if (tf.Id != unit.FileSymbolId)
                            {
                                AddRelationLocked(new AtlasRelation
                                {
                                    SourceId = unit.FileSymbolId,
                                    TargetId = tf.Id,
                                    Kind = AtlasRelationKind.Include
                                }, relationKeys);
                            }
                        }
                    }
                }

                // Call edges (grouped per caller so CallOrder is strictly 1, 2, 3... in execution order)
                var callOrderPerCaller = new Dictionary<string, int>(StringComparer.Ordinal);
                var seenCallerCallee = new HashSet<string>(StringComparer.Ordinal);

                foreach (var cs in unit.CallSites)
                {
                    AtlasSymbol callerSym;
                    if (!_symbolsById.TryGetValue(cs.CallerId, out callerSym)) continue;

                    AtlasSymbol callee = ResolveCallTargetLocked(
                        cs, callerSym, unit, allTypes, typesByShort, baseTypeIdsByDerived, methodsByOwnerAndName);

                    if (callee == null) continue;

                    string pairKey = cs.CallerId + "->" + callee.Id;
                    if (seenCallerCallee.Contains(pairKey)) continue;
                    seenCallerCallee.Add(pairKey);

                    int order;
                    callOrderPerCaller.TryGetValue(cs.CallerId, out order);
                    order++;
                    callOrderPerCaller[cs.CallerId] = order;

                    AddRelationLocked(new AtlasRelation
                    {
                        SourceId = cs.CallerId,
                        TargetId = callee.Id,
                        Kind = AtlasRelationKind.Call,
                        CallOrder = order,
                        CallSiteLine = cs.Line,
                        CallSiteColumn = cs.Column
                    }, relationKeys);
                }

                // Variable / Field usage edges
                foreach (var vu in unit.VarUses)
                {
                    AtlasSymbol userSym;
                    if (!_symbolsById.TryGetValue(vu.UserFuncId, out userSym)) continue;

                    AtlasSymbol varSym = ResolveVarTargetLocked(vu, userSym, varsByOwnerAndName);
                    if (varSym != null && varSym.Id != vu.UserFuncId)
                    {
                        AddRelationLocked(new AtlasRelation
                        {
                            SourceId = vu.UserFuncId,
                            TargetId = varSym.Id,
                            Kind = AtlasRelationKind.Use,
                            CallSiteLine = vu.Line,
                            CallSiteColumn = vu.Column
                        }, relationKeys);
                    }
                }
            }
        }

        private AtlasSymbol ResolveCallTargetLocked(
            ParsedCallSite cs,
            AtlasSymbol callerSym,
            ParsedFileUnit unit,
            Dictionary<string, ParsedTypeMeta> allTypes,
            Dictionary<string, List<ParsedTypeMeta>> typesByShort,
            Dictionary<string, List<string>> baseTypeIdsByDerived,
            Dictionary<string, List<AtlasSymbol>> methodsByOwnerAndName)
        {
            // Priority 1: Explicit receiver type hint (`_store.AddOrUpdate`, `Helper.InitializeAsync`, `new Foo()`)
            if (!string.IsNullOrEmpty(cs.ReceiverTypeHint))
            {
                string ownerShort = GetShortTypeName(cs.ReceiverTypeHint);
                var hit = LookupMethodOnTypeOrAncestors(ownerShort, cs.CalleeName, cs.ArgCount,
                    callerSym.Namespace, typesByShort, baseTypeIdsByDerived, methodsByOwnerAndName);
                if (hit != null) return hit;
            }

            // Priority 2: Bare call or `this.` call => enclosing class & its base classes
            if (string.IsNullOrEmpty(cs.ReceiverName) || cs.ReceiverName == "this")
            {
                if (!string.IsNullOrEmpty(callerSym.EnclosingClass))
                {
                    var hit = LookupMethodOnTypeOrAncestors(
                        GetShortTypeName(callerSym.EnclosingClass), cs.CalleeName, cs.ArgCount,
                        callerSym.Namespace, typesByShort, baseTypeIdsByDerived, methodsByOwnerAndName);
                    if (hit != null) return hit;
                }
            }

            // Priority 3: Global/namespace free function or unique method match
            List<AtlasSymbol> globalMatches;
            if (_symbolsByShortName.TryGetValue(cs.CalleeName, out globalMatches))
            {
                var funcCandidates = new List<AtlasSymbol>();
                for (int i = 0; i < globalMatches.Count; i++)
                {
                    if (globalMatches[i].Kind == AtlasSymbolKind.Function)
                        funcCandidates.Add(globalMatches[i]);
                }

                if (funcCandidates.Count == 1)
                {
                    return funcCandidates[0];
                }
                if (funcCandidates.Count > 1)
                {
                    // Score candidates: same file > same namespace > matching receiver name > matching param count
                    AtlasSymbol best = null;
                    int bestScore = int.MinValue;
                    foreach (var cand in funcCandidates)
                    {
                        int score = 0;
                        if (string.Equals(cand.FilePath, callerSym.FilePath, StringComparison.OrdinalIgnoreCase)) score += 40;
                        if (string.Equals(cand.Namespace, callerSym.Namespace, StringComparison.Ordinal)) score += 25;
                        if (!string.IsNullOrEmpty(cs.ReceiverName) &&
                            string.Equals(cand.EnclosingClass, cs.ReceiverName, StringComparison.OrdinalIgnoreCase)) score += 60;
                        if (cand.ParamCount == cs.ArgCount) score += 15;
                        if (!cand.IsDeclarationOnly) score += 5;
                        if (unit.UsingNamespaces.Contains(cand.Namespace)) score += 10;

                        if (score > bestScore)
                        {
                            bestScore = score;
                            best = cand;
                        }
                    }
                    // Only accept multi-candidate global match if reasonably confident (avoids noise like `ToString`/`Add`)
                    if (best != null && bestScore >= 25)
                        return best;
                }
            }

            return null;
        }

        private AtlasSymbol LookupMethodOnTypeOrAncestors(
            string typeShortName,
            string methodName,
            int argCount,
            string callerNs,
            Dictionary<string, List<ParsedTypeMeta>> typesByShort,
            Dictionary<string, List<string>> baseTypeIdsByDerived,
            Dictionary<string, List<AtlasSymbol>> methodsByOwnerAndName)
        {
            // Direct lookup by owner.method
            List<AtlasSymbol> direct;
            if (methodsByOwnerAndName.TryGetValue(typeShortName + "." + methodName, out direct) && direct.Count > 0)
            {
                return PickBestOverload(direct, argCount);
            }

            // Walk ancestors
            var meta = ResolveTypeMeta(typeShortName, typeShortName, callerNs, typesByShort);
            if (meta != null)
            {
                var ancestors = CollectAllAncestors(meta.TypeId, baseTypeIdsByDerived);
                foreach (var ancId in ancestors)
                {
                    AtlasSymbol ancSym;
                    if (_symbolsById.TryGetValue(ancId, out ancSym))
                    {
                        List<AtlasSymbol> ancMethods;
                        if (methodsByOwnerAndName.TryGetValue(ancSym.Name + "." + methodName, out ancMethods) && ancMethods.Count > 0)
                        {
                            return PickBestOverload(ancMethods, argCount);
                        }
                    }
                }
            }
            return null;
        }

        private static AtlasSymbol PickBestOverload(List<AtlasSymbol> list, int argCount)
        {
            if (list.Count == 1) return list[0];
            AtlasSymbol best = list[0];
            foreach (var s in list)
            {
                if (s.ParamCount == argCount && !s.IsDeclarationOnly) return s;
                if (s.ParamCount == argCount) best = s;
            }
            return best;
        }

        private AtlasSymbol ResolveVarTargetLocked(
            ParsedVarUse vu,
            AtlasSymbol userSym,
            Dictionary<string, List<AtlasSymbol>> varsByOwnerAndName)
        {
            if (!string.IsNullOrEmpty(vu.ReceiverTypeHint))
            {
                List<AtlasSymbol> list;
                if (varsByOwnerAndName.TryGetValue(GetShortTypeName(vu.ReceiverTypeHint) + "." + vu.VarName, out list) && list.Count > 0)
                    return list[0];
            }

            if (string.IsNullOrEmpty(vu.ReceiverName) || vu.ReceiverName == "this")
            {
                if (!string.IsNullOrEmpty(userSym.EnclosingClass))
                {
                    List<AtlasSymbol> list;
                    if (varsByOwnerAndName.TryGetValue(GetShortTypeName(userSym.EnclosingClass) + "." + vu.VarName, out list) && list.Count > 0)
                        return list[0];
                }
            }

            return null;
        }

        private List<AtlasSymbol> GetMemberFunctionsOfTypeLocked(string typeId)
        {
            var result = new List<AtlasSymbol>();
            List<AtlasRelation> rels;
            if (_outgoing.TryGetValue(typeId, out rels))
            {
                foreach (var r in rels)
                {
                    if (r.Kind == AtlasRelationKind.Member)
                    {
                        AtlasSymbol sym;
                        if (_symbolsById.TryGetValue(r.TargetId, out sym) && sym.Kind == AtlasSymbolKind.Function)
                            result.Add(sym);
                    }
                }
            }
            return result;
        }

        private static List<string> CollectAllAncestors(string typeId, Dictionary<string, List<string>> baseMap)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var order = new List<string>();
            var queue = new Queue<string>();
            queue.Enqueue(typeId);
            visited.Add(typeId);

            while (queue.Count > 0)
            {
                string cur = queue.Dequeue();
                List<string> bases;
                if (!baseMap.TryGetValue(cur, out bases)) continue;
                foreach (var b in bases)
                {
                    if (visited.Add(b))
                    {
                        order.Add(b);
                        queue.Enqueue(b);
                    }
                }
            }
            return order;
        }

        private static ParsedTypeMeta ResolveTypeMeta(
            string fullName,
            string shortName,
            string currentNamespace,
            Dictionary<string, List<ParsedTypeMeta>> typesByShort)
        {
            List<ParsedTypeMeta> list;
            if (!typesByShort.TryGetValue(shortName, out list) || list.Count == 0)
                return null;
            if (list.Count == 1)
                return list[0];

            // Prefer same namespace
            foreach (var tm in list)
            {
                if (string.Equals(tm.Namespace, currentNamespace, StringComparison.Ordinal))
                    return tm;
            }
            // Prefer suffix match on qualified name
            foreach (var tm in list)
            {
                string q = string.IsNullOrEmpty(tm.Namespace) ? tm.Name : (tm.Namespace + "." + tm.Name);
                if (q.EndsWith(fullName, StringComparison.Ordinal))
                    return tm;
            }
            return list[0];
        }

        private void RegisterSymbolLocked(AtlasSymbol sym)
        {
            _symbolsById[sym.Id] = sym;
            AddToMultiMap(_symbolsByShortName, sym.Name ?? "", sym);
            if (!string.IsNullOrEmpty(sym.FilePath))
            {
                AddToMultiMap(_symbolsByFile, sym.FilePath, sym);
            }
        }

        private void AddRelationLocked(AtlasRelation rel, HashSet<string> dedupKeys)
        {
            if (string.IsNullOrEmpty(rel.SourceId) || string.IsNullOrEmpty(rel.TargetId))
                return;

            string key = AtlasGraphEdge.BuildKey(rel.SourceId, rel.TargetId, rel.Kind);
            if (!dedupKeys.Add(key))
                return;

            _allRelations.Add(rel);
            AddToMultiMap(_outgoing, rel.SourceId, rel);
            AddToMultiMap(_incoming, rel.TargetId, rel);
        }

        private bool FindOwningProjectIdLocked(string filePath, out string projectId)
        {
            if (_fileToProjectId.TryGetValue(filePath, out projectId))
                return true;

            string dir = Path.GetDirectoryName(filePath);
            while (!string.IsNullOrEmpty(dir))
            {
                foreach (var ps in _projectSymbols)
                {
                    string projDir = Path.GetDirectoryName(ps.FilePath);
                    if (!string.IsNullOrEmpty(projDir) &&
                        string.Equals(dir, projDir, StringComparison.OrdinalIgnoreCase))
                    {
                        projectId = ps.Id;
                        return true;
                    }
                }
                dir = Path.GetDirectoryName(dir);
            }
            projectId = null;
            return false;
        }

        // ─── Project Discovery (.csproj / .vcxproj) ───────────────────────

        private static void DiscoverProjects(
            string rootDirectory,
            HashSet<string> ignoredDirs,
            List<AtlasSymbol> projSymbols,
            List<AtlasRelation> projRelations,
            Dictionary<string, string> fileToProj)
        {
            var projFiles = new List<string>();
            CollectFilesRecursive(rootDirectory, new HashSet<string>(new[] { ".csproj", ".vcxproj" }, StringComparer.OrdinalIgnoreCase), ignoredDirs, projFiles);

            var projIdByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var pf in projFiles)
            {
                string projName = Path.GetFileNameWithoutExtension(pf);
                string projId = CodeAtlasFileParser.MakeSymbolId(AtlasSymbolKind.Project, pf);
                projIdByPath[Path.GetFullPath(pf)] = projId;

                projSymbols.Add(new AtlasSymbol
                {
                    Id = projId,
                    UniqueName = projName,
                    Name = projName,
                    Kind = AtlasSymbolKind.Project,
                    FilePath = pf,
                    StartLine = 1,
                    EndLine = 1,
                    Language = Path.GetExtension(pf).Equals(".vcxproj", StringComparison.OrdinalIgnoreCase) ? "cpp" : "csharp"
                });
            }

            foreach (var pf in projFiles)
            {
                string srcId = projIdByPath[Path.GetFullPath(pf)];
                string projDir = Path.GetDirectoryName(pf) ?? "";
                try
                {
                    var doc = XDocument.Load(pf);
                    foreach (var el in doc.Descendants())
                    {
                        string localName = el.Name.LocalName;
                        if (localName == "ProjectReference")
                        {
                            var incAttr = el.Attribute("Include");
                            if (incAttr != null && !string.IsNullOrWhiteSpace(incAttr.Value))
                            {
                                string relPath = incAttr.Value.Replace('\\', Path.DirectorySeparatorChar);
                                string refFull = Path.GetFullPath(Path.Combine(projDir, relPath));
                                string targetId;
                                if (projIdByPath.TryGetValue(refFull, out targetId) && targetId != srcId)
                                {
                                    projRelations.Add(new AtlasRelation
                                    {
                                        SourceId = srcId,
                                        TargetId = targetId,
                                        Kind = AtlasRelationKind.ProjectDep
                                    });
                                }
                            }
                        }
                        else if (localName == "Compile" || localName == "ClCompile" || localName == "ClInclude")
                        {
                            var incAttr = el.Attribute("Include");
                            if (incAttr != null && !string.IsNullOrWhiteSpace(incAttr.Value) && !incAttr.Value.Contains("*"))
                            {
                                string relPath = incAttr.Value.Replace('\\', Path.DirectorySeparatorChar);
                                string full = Path.GetFullPath(Path.Combine(projDir, relPath));
                                fileToProj[full] = srcId;
                            }
                        }
                    }
                }
                catch
                {
                    // Ignore malformed project XML
                }
            }
        }

        private static List<string> EnumerateSourceFiles(string rootDir, HashSet<string> extSet, HashSet<string> ignoredDirs)
        {
            var results = new List<string>();
            if (string.IsNullOrEmpty(rootDir) || !Directory.Exists(rootDir))
                return results;

            CollectFilesRecursive(rootDir, extSet, ignoredDirs, results);
            return results;
        }

        private static void CollectFilesRecursive(string dir, HashSet<string> extSet, HashSet<string> ignoredDirs, List<string> results)
        {
            try
            {
                foreach (var file in Directory.GetFiles(dir))
                {
                    string ext = Path.GetExtension(file);
                    if (!string.IsNullOrEmpty(ext) && extSet.Contains(ext))
                        results.Add(file);
                }

                foreach (var sub in Directory.GetDirectories(dir))
                {
                    string folderName = Path.GetFileName(sub);
                    if (string.IsNullOrEmpty(folderName) || ignoredDirs.Contains(folderName))
                        continue;
                    CollectFilesRecursive(sub, extSet, ignoredDirs, results);
                }
            }
            catch
            {
                // Ignore inaccessible folders
            }
        }

        // ─── Query APIs ───────────────────────────────────────────────────

        public AtlasSymbol GetSymbol(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            lock (_sync)
            {
                AtlasSymbol s;
                return _symbolsById.TryGetValue(id, out s) ? s : null;
            }
        }

        public List<AtlasSymbol> GetAllSymbols()
        {
            lock (_sync)
            {
                return _symbolsById.Values.ToList();
            }
        }

        public List<AtlasSymbol> GetAllProjects()
        {
            lock (_sync)
            {
                return _symbolsById.Values.Where(s => s.Kind == AtlasSymbolKind.Project).ToList();
            }
        }

        public List<AtlasRelation> GetOutgoing(string symbolId, params AtlasRelationKind[] kinds)
        {
            lock (_sync)
            {
                List<AtlasRelation> list;
                if (!_outgoing.TryGetValue(symbolId, out list))
                    return new List<AtlasRelation>();

                if (kinds == null || kinds.Length == 0)
                    return new List<AtlasRelation>(list);

                var set = new HashSet<AtlasRelationKind>(kinds);
                return list.Where(r => set.Contains(r.Kind)).ToList();
            }
        }

        public List<AtlasRelation> GetIncoming(string symbolId, params AtlasRelationKind[] kinds)
        {
            lock (_sync)
            {
                List<AtlasRelation> list;
                if (!_incoming.TryGetValue(symbolId, out list))
                    return new List<AtlasRelation>();

                if (kinds == null || kinds.Length == 0)
                    return new List<AtlasRelation>(list);

                var set = new HashSet<AtlasRelationKind>(kinds);
                return list.Where(r => set.Contains(r.Kind)).ToList();
            }
        }

        public int GetCallerCount(string symbolId)
        {
            lock (_sync)
            {
                List<AtlasRelation> list;
                if (!_incoming.TryGetValue(symbolId, out list)) return 0;
                return list.Count(r => r.Kind == AtlasRelationKind.Call || r.Kind == AtlasRelationKind.Use);
            }
        }

        public int GetCalleeCount(string symbolId)
        {
            lock (_sync)
            {
                List<AtlasRelation> list;
                if (!_outgoing.TryGetValue(symbolId, out list)) return 0;
                return list.Count(r => r.Kind == AtlasRelationKind.Call || r.Kind == AtlasRelationKind.Use);
            }
        }

        public List<AtlasSymbol> FindSimilarByName(string shortName)
        {
            if (string.IsNullOrEmpty(shortName)) return new List<AtlasSymbol>();
            lock (_sync)
            {
                List<AtlasSymbol> list;
                if (_symbolsByShortName.TryGetValue(shortName, out list))
                    return list.Where(s => s.Kind != AtlasSymbolKind.File && s.Kind != AtlasSymbolKind.Directory).ToList();
                return new List<AtlasSymbol>();
            }
        }

        public List<AtlasSymbol> Search(AtlasSearchQuery query)
        {
            if (query == null) query = new AtlasSearchQuery();
            lock (_sync)
            {
                IEnumerable<AtlasSymbol> seq = _symbolsById.Values;

                if (query.KindFilter.HasValue && query.KindFilter.Value != AtlasSymbolKind.Unknown)
                {
                    var k = query.KindFilter.Value;
                    seq = seq.Where(s => s.Kind == k);
                }

                if (!string.IsNullOrWhiteSpace(query.NameFilter))
                {
                    string nf = query.NameFilter.Trim();
                    seq = seq.Where(s =>
                        (!string.IsNullOrEmpty(s.Name) && s.Name.IndexOf(nf, StringComparison.OrdinalIgnoreCase) >= 0) ||
                        (!string.IsNullOrEmpty(s.UniqueName) && s.UniqueName.IndexOf(nf, StringComparison.OrdinalIgnoreCase) >= 0));
                }

                if (!string.IsNullOrWhiteSpace(query.FileFilter))
                {
                    string ff = query.FileFilter.Trim();
                    seq = seq.Where(s => !string.IsNullOrEmpty(s.FilePath) &&
                        s.FilePath.IndexOf(ff, StringComparison.OrdinalIgnoreCase) >= 0);
                }

                if (query.LineFilter.HasValue && query.LineFilter.Value > 0)
                {
                    int ln = query.LineFilter.Value;
                    seq = seq.Where(s => s.StartLine <= ln && s.EndLine >= ln);
                }

                return seq
                    .OrderBy(s => s.Kind == AtlasSymbolKind.Function ? 0 : (s.Kind == AtlasSymbolKind.Class ? 1 : 2))
                    .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .Take(Math.Max(1, query.MaxResults))
                    .ToList();
            }
        }

        /// <summary>
        /// Resolves the best symbol for a VS editor cursor location (Alt+F / Sync Cursor).
        /// Priority: exact token match in file -> token match globally -> enclosing function -> enclosing class -> file symbol.
        /// </summary>
        public AtlasSymbol FindSymbolAtCursor(string filePath, int line, string wordUnderCursor)
        {
            lock (_sync)
            {
                List<AtlasSymbol> fileSyms;
                _symbolsByFile.TryGetValue(filePath ?? "", out fileSyms);

                // 1. Word under cursor matches a symbol declared in this file on/near this line
                if (!string.IsNullOrEmpty(wordUnderCursor))
                {
                    string shortWord = GetShortTypeName(wordUnderCursor);
                    if (fileSyms != null)
                    {
                        var exactLine = fileSyms.FirstOrDefault(s =>
                            string.Equals(s.Name, shortWord, StringComparison.Ordinal) &&
                            Math.Abs(s.StartLine - line) <= 2 &&
                            s.Kind != AtlasSymbolKind.File);
                        if (exactLine != null) return exactLine;
                    }

                    // 2. Word under cursor matches a symbol called/referenced in the enclosing function
                    var enclosingFn = FindEnclosingSymbolLocked(fileSyms, line, AtlasSymbolKind.Function);
                    if (enclosingFn != null)
                    {
                        List<AtlasRelation> outRels;
                        if (_outgoing.TryGetValue(enclosingFn.Id, out outRels))
                        {
                            foreach (var r in outRels)
                            {
                                AtlasSymbol target;
                                if (_symbolsById.TryGetValue(r.TargetId, out target) &&
                                    string.Equals(target.Name, shortWord, StringComparison.Ordinal))
                                {
                                    return target;
                                }
                            }
                        }
                    }

                    // 3. Global match by qualified or short name
                    List<AtlasSymbol> globalHits;
                    if (_symbolsByShortName.TryGetValue(shortWord, out globalHits) && globalHits.Count > 0)
                    {
                        // Prefer qualified match if word contained '.' or '::'
                        if (wordUnderCursor.Contains(".") || wordUnderCursor.Contains("::"))
                        {
                            string norm = wordUnderCursor.Replace("::", ".");
                            var qHit = globalHits.FirstOrDefault(s =>
                                !string.IsNullOrEmpty(s.UniqueName) &&
                                s.UniqueName.EndsWith(norm, StringComparison.OrdinalIgnoreCase));
                            if (qHit != null) return qHit;
                        }

                        var inSameFile = globalHits.FirstOrDefault(s =>
                            string.Equals(s.FilePath, filePath, StringComparison.OrdinalIgnoreCase) &&
                            s.Kind != AtlasSymbolKind.File);
                        if (inSameFile != null) return inSameFile;

                        var preferred = globalHits.FirstOrDefault(s =>
                            s.Kind == AtlasSymbolKind.Function ||
                            s.Kind == AtlasSymbolKind.Class ||
                            s.Kind == AtlasSymbolKind.Struct ||
                            s.Kind == AtlasSymbolKind.Interface ||
                            s.Kind == AtlasSymbolKind.Variable);
                        if (preferred != null) return preferred;
                    }
                }

                // 4. Enclosing function at line
                if (fileSyms != null)
                {
                    var fn = FindEnclosingSymbolLocked(fileSyms, line, AtlasSymbolKind.Function);
                    if (fn != null) return fn;

                    // 5. Enclosing class/struct/interface
                    var cls = fileSyms
                        .Where(s => (s.Kind == AtlasSymbolKind.Class || s.Kind == AtlasSymbolKind.Struct || s.Kind == AtlasSymbolKind.Interface) &&
                                    s.StartLine <= line && s.EndLine >= line)
                        .OrderBy(s => s.LineCount)
                        .FirstOrDefault();
                    if (cls != null) return cls;

                    // 6. File itself
                    var fileSym = fileSyms.FirstOrDefault(s => s.Kind == AtlasSymbolKind.File);
                    if (fileSym != null) return fileSym;
                }

                return null;
            }
        }

        public AtlasSymbol FindEnclosingSymbol(string filePath, int line)
        {
            lock (_sync)
            {
                List<AtlasSymbol> fileSyms;
                if (!_symbolsByFile.TryGetValue(filePath ?? "", out fileSyms))
                    return null;

                var fn = FindEnclosingSymbolLocked(fileSyms, line, AtlasSymbolKind.Function);
                if (fn != null) return fn;

                return fileSyms
                    .Where(s => s.Kind != AtlasSymbolKind.File && s.Kind != AtlasSymbolKind.Namespace &&
                                s.StartLine <= line && s.EndLine >= line)
                    .OrderBy(s => s.LineCount)
                    .FirstOrDefault();
            }
        }

        private static AtlasSymbol FindEnclosingSymbolLocked(List<AtlasSymbol> fileSyms, int line, AtlasSymbolKind kind)
        {
            if (fileSyms == null || line <= 0) return null;
            return fileSyms
                .Where(s => s.Kind == kind && s.StartLine <= line && s.EndLine >= line)
                .OrderBy(s => s.LineCount)
                .FirstOrDefault();
        }

        /// <summary>
        /// Fast, 100% local solution-wide whole-word reference search.
        /// Replaces CodeAtlasVSIX's fragile Find-Results-1 UI scraping.
        /// </summary>
        public List<AtlasReferenceHit> FindReferencesLocal(string symbolName, int maxHits = 120, CancellationToken ct = default(CancellationToken))
        {
            var hits = new List<AtlasReferenceHit>();
            if (string.IsNullOrWhiteSpace(symbolName)) return hits;

            List<string> files;
            lock (_sync)
            {
                files = _parsedUnitsByFile.Keys.ToList();
            }

            var rx = new Regex(@"\b" + Regex.Escape(symbolName) + @"\b", RegexOptions.Compiled);

            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                if (hits.Count >= maxHits) break;
                if (!File.Exists(file)) continue;

                try
                {
                    var lines = File.ReadAllLines(file, Encoding.UTF8);
                    for (int li = 0; li < lines.Length && hits.Count < maxHits; li++)
                    {
                        string text = lines[li];
                        if (text.IndexOf(symbolName, StringComparison.Ordinal) < 0)
                            continue;

                        var m = rx.Match(text);
                        if (m.Success)
                        {
                            string preview = text.Trim();
                            if (preview.Length > 100) preview = preview.Substring(0, 100) + "...";
                            hits.Add(new AtlasReferenceHit
                            {
                                FilePath = file,
                                Line = li + 1,
                                Column = m.Index + 1,
                                Preview = preview
                            });
                        }
                    }
                }
                catch
                {
                    // Skip unreadable file
                }
            }

            return hits;
        }

        // ─── Local Index Cache Persistence ────────────────────────────────

        public void SaveCache(string cacheFilePath)
        {
            AtlasIndexCacheDto dto;
            lock (_sync)
            {
                dto = new AtlasIndexCacheDto
                {
                    Version = 1,
                    RootDir = RootDirectory,
                    IndexedAtTicks = DateTime.Now.Ticks,
                    Symbols = _symbolsById.Values.ToList(),
                    Relations = _allRelations.ToList()
                };
            }

            string dir = Path.GetDirectoryName(cacheFilePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            var ser = new DataContractJsonSerializer(typeof(AtlasIndexCacheDto));
            using (var fs = new FileStream(cacheFilePath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                ser.WriteObject(fs, dto);
            }
        }

        public bool LoadCache(string cacheFilePath)
        {
            if (string.IsNullOrEmpty(cacheFilePath) || !File.Exists(cacheFilePath))
                return false;

            try
            {
                var ser = new DataContractJsonSerializer(typeof(AtlasIndexCacheDto));
                AtlasIndexCacheDto dto;
                using (var fs = new FileStream(cacheFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    dto = ser.ReadObject(fs) as AtlasIndexCacheDto;
                }
                if (dto == null || dto.Symbols == null) return false;

                lock (_sync)
                {
                    RootDirectory = dto.RootDir;
                    _symbolsById.Clear();
                    _symbolsByShortName.Clear();
                    _symbolsByFile.Clear();
                    _outgoing.Clear();
                    _incoming.Clear();
                    _allRelations.Clear();
                    _parsedUnitsByFile.Clear();

                    foreach (var s in dto.Symbols)
                    {
                        RegisterSymbolLocked(s);
                        if (s.Kind == AtlasSymbolKind.File && !string.IsNullOrEmpty(s.FilePath))
                        {
                            _parsedUnitsByFile[s.FilePath] = new ParsedFileUnit { FilePath = s.FilePath, FileSymbolId = s.Id, Language = s.Language };
                        }
                    }
                    var dedup = new HashSet<string>(StringComparer.Ordinal);
                    if (dto.Relations != null)
                    {
                        foreach (var r in dto.Relations)
                            AddRelationLocked(r, dedup);
                    }
                }

                Stats = ComputeStats(0);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private AtlasIndexStats ComputeStats(long elapsedMs)
        {
            lock (_sync)
            {
                return new AtlasIndexStats
                {
                    ProjectCount = _symbolsById.Values.Count(s => s.Kind == AtlasSymbolKind.Project),
                    FileCount = _symbolsById.Values.Count(s => s.Kind == AtlasSymbolKind.File),
                    TypeCount = _symbolsById.Values.Count(s =>
                        s.Kind == AtlasSymbolKind.Class || s.Kind == AtlasSymbolKind.Struct ||
                        s.Kind == AtlasSymbolKind.Interface || s.Kind == AtlasSymbolKind.Enum),
                    FunctionCount = _symbolsById.Values.Count(s => s.Kind == AtlasSymbolKind.Function),
                    VariableCount = _symbolsById.Values.Count(s => s.Kind == AtlasSymbolKind.Variable),
                    RelationCount = _allRelations.Count,
                    ElapsedMs = elapsedMs,
                    IndexedAtLocal = DateTime.Now
                };
            }
        }

        private static string GetShortTypeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            int idx = name.LastIndexOf('.');
            int idx2 = name.LastIndexOf("::", StringComparison.Ordinal);
            int cut = Math.Max(idx, idx2 >= 0 ? idx2 + 1 : -1);
            return cut >= 0 && cut + 1 < name.Length ? name.Substring(cut + 1) : name;
        }

        private static void AddToMultiMap<TKey, TVal>(Dictionary<TKey, List<TVal>> map, TKey key, TVal val)
        {
            List<TVal> list;
            if (!map.TryGetValue(key, out list))
            {
                list = new List<TVal>();
                map[key] = list;
            }
            list.Add(val);
        }
    }
}
