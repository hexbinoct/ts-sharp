// Mirrors tools/oracle/dump.go (the Go oracle's dump writers) line by line; the format is specified in
// docs/ORACLE.md and must be reproduced byte for byte. Every dump is pure ASCII.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Localization;
using TsSharp.Parsing;
using TsSharp.Scanning;

namespace TsSharp.Baselines.Dump;

/// <summary>Which dumps to produce for one run (a parse is shared by every mode that needs a tree).</summary>
[Flags]
internal enum DumpModes
{
    None = 0,
    Tokens = 1,
    Ast = 2,
    ParseDiag = 4,
    Parents = 8,
    All = Tokens | Ast | ParseDiag,
}

/// <summary>One parse input from the oracle's manifest, with the text we resolved for it.</summary>
internal sealed record DumpInput(string FileName, ScriptKind ScriptKind, bool Jsx, bool Force, int Length, string Text);

/// <summary>
/// Output buffers of one test file, one per requested mode (dump.go: <c>outputs</c>). Positions need no conversion:
/// C# text is UTF-16 already, which is exactly what dump.go's <c>posMap</c> converts Go byte offsets to.
/// </summary>
internal sealed class DumpOutputs
{
    public StringBuilder? Tokens;
    public StringBuilder? Ast;
    public StringBuilder? ParseDiag;
    public StringBuilder? Parents;

    public DumpOutputs(DumpModes modes)
    {
        if ((modes & DumpModes.Tokens) != 0) Tokens = new StringBuilder(4096);
        if ((modes & DumpModes.Ast) != 0) Ast = new StringBuilder(4096);
        if ((modes & DumpModes.ParseDiag) != 0) ParseDiag = new StringBuilder(1024);
        if ((modes & DumpModes.Parents) != 0) Parents = new StringBuilder(256);
    }

    public void AppendToAll(string s)
    {
        Tokens?.Append(s);
        Ast?.Append(s);
        ParseDiag?.Append(s);
        Parents?.Append(s);
    }
}

internal static class DumpWriter
{
    // ---------------------------------------------------------------------------
    // String escaping (dump.go: quote). Printable ASCII except '"' and '\' is written as is; '"' and '\' are
    // backslash-escaped; every other UTF-16 code unit is written as \uXXXX (uppercase hex). Go prints a
    // supplementary code point as its surrogate pair and a CESU-8 lone surrogate as that surrogate, which is
    // exactly the per-code-unit escaping of the UTF-16 string. (Go's \xHH case for invalid UTF-8 has no
    // UTF-16 counterpart; see ORACLE.md for the one known corpus difference.)
    // TODO(bind): the binder's internal symbol-name prefix U+FFFE must print as \xFE in the bind dump.

    public static void Quote(StringBuilder sb, string? s)
    {
        sb.Append('"');
        if (s is not null)
        {
            ReadOnlySpan<char> span = s;
            int run = 0;
            for (int i = 0; i < span.Length; i++)
            {
                char c = span[i];
                if (c >= 0x20 && c < 0x7F && c != '"' && c != '\\') continue;
                if (i > run) sb.Append(span[run..i]);
                run = i + 1;
                if (c == '"' || c == '\\')
                {
                    sb.Append('\\').Append(c);
                }
                else
                {
                    sb.Append("\\u");
                    AppendHex4(sb, c);
                }
            }
            if (run < span.Length) sb.Append(span[run..]);
        }
        sb.Append('"');
    }

    public static string Quote(string? s)
    {
        var sb = new StringBuilder((s?.Length ?? 0) + 2);
        Quote(sb, s);
        return sb.ToString();
    }

    private static void AppendHex4(StringBuilder sb, char c)
    {
        const string Hex = "0123456789ABCDEF";
        sb.Append(Hex[(c >> 12) & 0xF]).Append(Hex[(c >> 8) & 0xF]).Append(Hex[(c >> 4) & 0xF]).Append(Hex[c & 0xF]);
    }

    private static void AppendInt(StringBuilder sb, int value)
    {
        Span<char> buf = stackalloc char[11];
        value.TryFormat(buf, out int n, default, CultureInfo.InvariantCulture);
        sb.Append(buf[..n]);
    }

    private static void AppendUInt(StringBuilder sb, uint value)
    {
        Span<char> buf = stackalloc char[10];
        value.TryFormat(buf, out int n, default, CultureInfo.InvariantCulture);
        sb.Append(buf[..n]);
    }

    // dump.go: kindName = strings.TrimPrefix(k.String(), "Kind"). Cached: Kind.String() is a table lookup but the
    // trim would allocate per token.
    private static readonly string[] s_kindNames = BuildKindNames();

    private static string[] BuildKindNames()
    {
        var names = new string[(int)Kind.Count + 8];
        for (int i = 0; i < names.Length; i++) names[i] = TrimKind(((Kind)i).String());
        return names;
    }

    private static string TrimKind(string s) => s.StartsWith("Kind", StringComparison.Ordinal) ? s[4..] : s;

    public static string KindName(Kind k)
    {
        int i = (int)k;
        return i >= 0 && i < s_kindNames.Length ? s_kindNames[i] : TrimKind(k.String());
    }

    // dump.go: scriptKindName = strings.TrimPrefix(k.String(), "ScriptKind")
    public static string ScriptKindName(ScriptKind k)
    {
        string s = k.String();
        return s.StartsWith("ScriptKind", StringComparison.Ordinal) ? s["ScriptKind".Length..] : s;
    }

    // dump.go: sectionHeader
    public static string SectionHeader(DumpInput f) =>
        "==== " + f.FileName + " " + ScriptKindName(f.ScriptKind) + " jsx=" + (f.Jsx ? "1" : "0") + " force=" + (f.Force ? "1" : "0") + "\n";

    // dump.go: firstLine (harness.go)
    private static string FirstLine(string s)
    {
        int i = s.AsSpan().IndexOfAny('\r', '\n');
        if (i >= 0) s = s[..i];
        return s.Replace('\t', ' ');
    }

    // ---------------------------------------------------------------------------
    // Per-input output (dump.go: dumpFile)

    /// <summary>Appends the dumps of one input to every requested mode. An exception in any step is recorded in the
    /// dumps as "!! crash: ..." and returned (null when there was none).</summary>
    public static string? DumpFile(DumpInput f, DumpOutputs outputs)
    {
        outputs.AppendToAll(SectionHeader(f));
        try
        {
            if (outputs.Tokens is not null) DumpTokens(outputs.Tokens, f);
            bool needTree = outputs.Ast is not null || outputs.ParseDiag is not null || outputs.Parents is not null;
            if (!needTree) return null;
            SourceFile file = ParserUtil.ParseSourceFile(ParseOptionsOf(f), f.Text, f.ScriptKind);
            if (outputs.ParseDiag is StringBuilder pd)
            {
                DumpDiagnostics(pd, "parse", file.Diagnostics(), file);
                DumpDiagnostics(pd, "js", file.JSDiagnostics(), file);
                DumpDiagnostics(pd, "jsdoc", file.JSDocDiagnostics(), file);
            }
            if (outputs.Ast is StringBuilder ast)
            {
                new AstDumper(file, ast).Walk();
            }
            if (outputs.Parents is StringBuilder parents)
            {
                ParentChecker.Check(file).WriteDump(parents);
            }
            return null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            string crash = FirstLine(e.Message);
            outputs.AppendToAll("!! crash: " + Quote(crash) + "\n");
            return crash.Length == 0 ? e.GetType().Name : crash;
        }
    }

    /// <summary>SourceFile.ParseOptions() as the Go harness builds it: the rooted file name, its case-sensitive path
    /// key (the test VFS is case sensitive) and the module-indicator options from the manifest.</summary>
    internal static SourceFileParseOptions ParseOptionsOf(DumpInput f)
    {
        var fileName = (TsSharp.TsPath.RootedFilePath)f.FileName;
        return new SourceFileParseOptions
        {
            FileName = fileName,
            PathKey = TsSharp.TsPath.CaseSensitivityExtensions.PathKey(TsSharp.TsPath.CaseSensitivity.CaseSensitive, (TsSharp.TsPath.RootedPath)fileName),
            ExternalModuleIndicatorOptions = new ExternalModuleIndicatorOptions { JSX = f.Jsx, Force = f.Force },
        };
    }

    // ---------------------------------------------------------------------------
    // tokens (dump.go: dumpTokens)

    private static void DumpTokens(StringBuilder sb, DumpInput f)
    {
        Scanner s = Scanner.NewScanner();
        s.SetText(f.Text);
        s.SetLanguageVariant(LanguageVariantOf(f.ScriptKind));
        var pending = new StringBuilder();
        s.SetOnError((Message message, int start, int length, ReadOnlySpan<object> args) =>
        {
            string text = DiagnosticsUtil.Localize(Locale.Default, message, "", DiagnosticsUtil.StringifyArgs(args!));
            pending.Append("  ! ");
            AppendInt(pending, message.Code());
            pending.Append(' ');
            AppendInt(pending, start);
            pending.Append(' ');
            AppendInt(pending, length);
            pending.Append(' ');
            Quote(pending, text);
            pending.Append('\n');
        });
        int limit = 4 * f.Text.Length + 16;
        for (int i = 0; ; i++)
        {
            Kind kind = s.Scan();
            sb.Append(KindName(kind)).Append(' ');
            AppendInt(sb, s.TokenFullStart());
            sb.Append(' ');
            AppendInt(sb, s.TokenStart());
            sb.Append(' ');
            AppendInt(sb, s.TokenEnd());
            sb.Append(' ');
            AppendUInt(sb, (uint)s.TokenFlags());
            if (TokenHasValue(kind))
            {
                sb.Append(' ');
                Quote(sb, s.TokenValue());
            }
            sb.Append('\n');
            if (pending.Length > 0)
            {
                sb.Append(pending);
                pending.Clear();
            }
            if (kind == Kind.EndOfFile) break;
            if (i > limit)
            {
                sb.Append("!! runaway scanner\n");
                break;
            }
        }
    }

    // parser.getLanguageVariant
    private static LanguageVariant LanguageVariantOf(ScriptKind kind) => kind switch
    {
        ScriptKind.TSX or ScriptKind.JSX or ScriptKind.JS or ScriptKind.JSON => LanguageVariant.JSX,
        _ => LanguageVariant.Standard,
    };

    private static bool TokenHasValue(Kind kind) =>
        kind == Kind.Identifier || kind == Kind.PrivateIdentifier
        || (kind >= Kind.FirstKeyword && kind <= Kind.LastKeyword)
        || (kind >= Kind.FirstLiteralToken && kind <= Kind.LastTemplateToken);

    // ---------------------------------------------------------------------------
    // parsediag (dump.go: dumpDiagnostics / writeDiagnosticLine / writeChain)

    private static void DumpDiagnostics(StringBuilder sb, string group, IReadOnlyList<Diagnostic>? diags, SourceFile file)
    {
        int count = diags?.Count ?? 0;
        sb.Append(group).Append(' ');
        AppendInt(sb, count);
        sb.Append('\n');
        for (int i = 0; i < count; i++) WriteDiagnosticLine(sb, "  ", "", diags![i], file);
    }

    // "<indent><prefix><code> <start> <length> <category>[ file=...] <message>", then the message chain and the
    // related information, each two spaces deeper than the line. Positions are in the diagnostic's own file, which
    // is UTF-16 already.
    private static void WriteDiagnosticLine(StringBuilder sb, string indent, string prefix, Diagnostic d, SourceFile file)
    {
        int start = d.Pos();
        int length = d.End() - start;
        sb.Append(indent).Append(prefix);
        AppendInt(sb, d.Code());
        sb.Append(' ');
        AppendInt(sb, start);
        sb.Append(' ');
        AppendInt(sb, length);
        sb.Append(' ').Append(d.Category().Name());
        SourceFile? df = d.File();
        if (df is not null && !ReferenceEquals(df, file))
        {
            sb.Append(" file=");
            Quote(sb, df.FileName().AsString());
        }
        sb.Append(' ');
        Quote(sb, d.Localize(Locale.Default));
        sb.Append('\n');
        string deeper = indent + "  ";
        List<Diagnostic>? chain = d.MessageChain();
        if (chain is not null)
        {
            foreach (Diagnostic c in chain) WriteChain(sb, deeper, c);
        }
        List<Diagnostic>? related = d.RelatedInformation();
        if (related is not null)
        {
            foreach (Diagnostic r in related) WriteDiagnosticLine(sb, deeper, "related ", r, file);
        }
    }

    private static void WriteChain(StringBuilder sb, string indent, Diagnostic d)
    {
        sb.Append(indent).Append("chain ");
        AppendInt(sb, d.Code());
        sb.Append(' ').Append(d.Category().Name()).Append(' ');
        Quote(sb, d.Localize(Locale.Default));
        sb.Append('\n');
        List<Diagnostic>? chain = d.MessageChain();
        if (chain is not null)
        {
            string deeper = indent + "  ";
            foreach (Diagnostic c in chain) WriteChain(sb, deeper, c);
        }
    }

    // ---------------------------------------------------------------------------
    // ast (dump.go: astDumper)

    private sealed class AstDumper
    {
        private readonly SourceFile _file;
        private readonly StringBuilder _sb;
        private readonly Visitor _visitChild;
        private int _depth;

        public AstDumper(SourceFile file, StringBuilder sb)
        {
            _file = file;
            _sb = sb;
            _visitChild = VisitChild;
        }

        public void Walk() => Node(_file, isJSDoc: false);

        private bool VisitChild(Node c)
        {
            Node(c, isJSDoc: false);
            return false;
        }

        private void Node(Node n, bool isJSDoc)
        {
            StringBuilder sb = _sb;
            for (int i = 0; i < _depth; i++) sb.Append("  ");
            if (isJSDoc) sb.Append("jsdoc:");
            sb.Append(KindName(n.Kind)).Append(' ');
            AppendInt(sb, n.Pos());
            sb.Append(' ');
            AppendInt(sb, n.End());
            sb.Append(' ');
            AppendUInt(sb, (uint)n.Flags);
            WriteAttributes(sb, n);
            sb.Append('\n');
            _depth++;
            Node[]? jsdoc = n.JSDoc(_file);
            if (jsdoc is not null)
            {
                foreach (Node j in jsdoc) Node(j, isJSDoc: true);
            }
            n.ForEachChild(_visitChild);
            _depth--;
        }
    }

    // dump.go: writeAttributes — the scalar (non-child) data of a node, in a fixed order.
    private static void WriteAttributes(StringBuilder sb, Node n)
    {
        switch (n.Kind)
        {
            case Kind.Identifier:
            case Kind.PrivateIdentifier:
            case Kind.JSDocText:
            case Kind.JSDocLink:
            case Kind.JSDocLinkCode:
            case Kind.JSDocLinkPlain:
                sb.Append(" text=");
                Quote(sb, n.Text());
                break;
        }
        if (n.LiteralLikeData() is LiteralLikeNodeBase lit)
        {
            sb.Append(" text=");
            Quote(sb, lit.Text);
            sb.Append(" tokenFlags=");
            AppendUInt(sb, (uint)lit.TokenFlags);
        }
        if (n.TemplateLiteralLikeData() is TemplateLiteralLikeNodeBase tpl)
        {
            sb.Append(" rawText=");
            Quote(sb, tpl.RawText);
            sb.Append(" templateFlags=");
            AppendUInt(sb, (uint)tpl.TemplateFlags);
        }
        switch (n.Kind)
        {
            case Kind.PrefixUnaryExpression:
                KindAttr(sb, "operator", n.AsPrefixUnaryExpression().Operator);
                break;
            case Kind.PostfixUnaryExpression:
                KindAttr(sb, "operator", n.AsPostfixUnaryExpression().Operator);
                break;
            case Kind.TypeOperator:
                KindAttr(sb, "operator", n.AsTypeOperatorNode().Operator);
                break;
            case Kind.HeritageClause:
                KindAttr(sb, "token", n.AsHeritageClause().Token);
                break;
            case Kind.ImportAttributes:
                KindAttr(sb, "token", n.AsImportAttributes().Token);
                BoolAttr(sb, "multiLine", n.AsImportAttributes().MultiLine);
                break;
            case Kind.MetaProperty:
                KindAttr(sb, "keywordToken", n.AsMetaProperty().KeywordToken);
                break;
            case Kind.ModuleDeclaration:
                KindAttr(sb, "keyword", n.AsModuleDeclaration().Keyword);
                break;
            case Kind.ImportClause:
                if (n.AsImportClause().PhaseModifier is var k && k != Kind.Unknown) KindAttr(sb, "phaseModifier", k);
                break;
            case Kind.Block:
                BoolAttr(sb, "multiLine", n.AsBlock().MultiLine);
                break;
            case Kind.ArrayLiteralExpression:
                BoolAttr(sb, "multiLine", n.AsArrayLiteralExpression().MultiLine);
                break;
            case Kind.ObjectLiteralExpression:
                BoolAttr(sb, "multiLine", n.AsObjectLiteralExpression().MultiLine);
                break;
            case Kind.ExportAssignment:
                BoolAttr(sb, "isExportEquals", n.AsExportAssignment().IsExportEquals);
                break;
            case Kind.ExportSpecifier:
                BoolAttr(sb, "isTypeOnly", n.AsExportSpecifier().IsTypeOnly);
                break;
            case Kind.ImportSpecifier:
                BoolAttr(sb, "isTypeOnly", n.AsImportSpecifier().IsTypeOnly);
                break;
            case Kind.ImportEqualsDeclaration:
                BoolAttr(sb, "isTypeOnly", n.AsImportEqualsDeclaration().IsTypeOnly);
                break;
            case Kind.ExportDeclaration:
                BoolAttr(sb, "isTypeOnly", n.AsExportDeclaration().IsTypeOnly);
                break;
            case Kind.ImportType:
                BoolAttr(sb, "isTypeOf", n.AsImportTypeNode().IsTypeOf);
                break;
            case Kind.JsxText:
                BoolAttr(sb, "containsOnlyTriviaWhiteSpaces", n.AsJsxText().ContainsOnlyTriviaWhiteSpaces);
                break;
            case Kind.JSDocTypeLiteral:
                BoolAttr(sb, "isArrayType", n.AsJSDocTypeLiteral().IsArrayType);
                break;
            case Kind.JSDocParameterTag:
            case Kind.JSDocPropertyTag:
                JSDocParameterOrPropertyTag tag = n.AsJSDocParameterOrPropertyTag();
                BoolAttr(sb, "isBracketed", tag.IsBracketed);
                BoolAttr(sb, "isNameFirst", tag.IsNameFirst);
                break;
        }
    }

    private static void KindAttr(StringBuilder sb, string name, Kind k) => sb.Append(' ').Append(name).Append('=').Append(KindName(k));

    private static void BoolAttr(StringBuilder sb, string name, bool v)
    {
        if (v) sb.Append(' ').Append(name);
    }
}
