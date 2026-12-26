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
    Bind = 16,
    Format = 32,
    All = Tokens | Ast | ParseDiag | Bind,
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
    public StringBuilder? Bind;
    public StringBuilder? Format;

    public DumpOutputs(DumpModes modes)
    {
        if ((modes & DumpModes.Tokens) != 0) Tokens = new StringBuilder(4096);
        if ((modes & DumpModes.Ast) != 0) Ast = new StringBuilder(4096);
        if ((modes & DumpModes.ParseDiag) != 0) ParseDiag = new StringBuilder(1024);
        if ((modes & DumpModes.Parents) != 0) Parents = new StringBuilder(256);
        if ((modes & DumpModes.Bind) != 0) Bind = new StringBuilder(4096);
        if ((modes & DumpModes.Format) != 0) Format = new StringBuilder(4096);
    }

    public void AppendToAll(string s)
    {
        Tokens?.Append(s);
        Ast?.Append(s);
        ParseDiag?.Append(s);
        Parents?.Append(s);
        Bind?.Append(s);
        Format?.Append(s);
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
    // In the bind dump (internalPrefix), the binder's internal symbol-name prefix U+FFFE prints as \xFE: it is the
    // invalid UTF-8 byte 0xFE in Go (ast.InternalSymbolNamePrefix).

    public static void Quote(StringBuilder sb, string? s) => Quote(sb, s, internalPrefix: false);

    public static void Quote(StringBuilder sb, string? s, bool internalPrefix)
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
                else if (internalPrefix && c == AstUtil.InternalSymbolNamePrefixChar)
                {
                    sb.Append("\\xFE");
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
    public static string? DumpFile(DumpInput f, DumpOutputs outputs) => DumpFile(f, outputs, null, out _);

    /// <param name="previous">The file with another text, to parse this one with (<c>check-reparse</c>).</param>
    /// <param name="file">The parsed and, if it was dumped so, bound file.</param>
    public static string? DumpFile(DumpInput f, DumpOutputs outputs, SourceFile? previous, out SourceFile? file)
    {
        file = null;
        outputs.AppendToAll(SectionHeader(f));
        try
        {
            if (outputs.Tokens is not null) DumpTokens(outputs.Tokens, f);
            bool needTree = outputs.Ast is not null || outputs.ParseDiag is not null || outputs.Parents is not null || outputs.Bind is not null || outputs.Format is not null;
            if (!needTree) return null;
            file = ParserUtil.ParseSourceFile(ParseOptionsOf(f), f.Text, f.ScriptKind, previous);
            if (outputs.ParseDiag is StringBuilder pd)
            {
                DumpDiagnostics(pd, "parse", file.Diagnostics(), file);
                DumpDiagnostics(pd, "js", file.JSDiagnostics(), file);
                DumpDiagnostics(pd, "jsdoc", file.JSDocDiagnostics(), file);
            }
            if (outputs.Format is not null) FormatDump.Dump(outputs.Format, file);
            Dictionary<Node, NodeFlags>? preBindFlags = null;
            if (outputs.Ast is not null || outputs.Bind is not null)
            {
                // The ast walk also forces lazy JSDoc parsing, which must happen before binding (dump.go).
                var d = new AstDumper(file, outputs.Ast ?? new StringBuilder(), outputs.Bind is not null);
                d.Walk();
                preBindFlags = d.Flags;
            }
            if (outputs.Parents is StringBuilder parents)
            {
                ParentChecker.Check(file).WriteDump(parents);
            }
            if (outputs.Bind is StringBuilder bind)
            {
                TsSharp.Binding.BinderUtil.BindSourceFile(file, inParts: previous is not null);
                // Dry run first: it assigns the dump ids (#n) of every symbol, so that the real run can rewrite the
                // process-global ids that tsgo embeds in some internal symbol names (see NormalizeName).
                var bd = new BindDumper(file, new StringBuilder());
                bd.Dump(preBindFlags!);
                bd.PrepareNormalization();
                bd.Sb = bind;
                bd.Dump(preBindFlags!);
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
    internal static void WriteDiagnosticLine(StringBuilder sb, string indent, string prefix, Diagnostic d, SourceFile? file)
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

        // flags before binding, for the bind dump (null when not needed)
        public readonly Dictionary<Node, NodeFlags>? Flags;

        public AstDumper(SourceFile file, StringBuilder sb, bool recordFlags = false)
        {
            _file = file;
            _sb = sb;
            _visitChild = VisitChild;
            if (recordFlags) Flags = new Dictionary<Node, NodeFlags>(ReferenceEqualityComparer.Instance);
        }

        public void Walk() => Node(_file, isJSDoc: false);

        private bool VisitChild(Node c)
        {
            Node(c, isJSDoc: false);
            return false;
        }

        private void Node(Node n, bool isJSDoc)
        {
            if (Flags is not null) Flags[n] = n.Flags;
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

    // ---------------------------------------------------------------------------
    // bind (dump.go: bindDumper)

    private sealed class BindDumper
    {
        private readonly SourceFile _file;
        public StringBuilder Sb;
        private readonly Dictionary<Symbol, int> _ids = new(ReferenceEqualityComparer.Instance);
        // symbols whose details are still to be written, in first-reference order
        private readonly List<Symbol> _queue = [];
        private readonly HashSet<Symbol> _queued = new(ReferenceEqualityComparer.Instance);
        // for NormalizeName (null during the dry run)
        private Dictionary<ulong, Symbol>? _symbolsByID;
        private Dictionary<ulong, Node>? _nodesByID;
        private Dictionary<Node, NodeFlags> _preBindFlags = null!;
        private readonly Visitor _walk;

        public BindDumper(SourceFile file, StringBuilder sb)
        {
            _file = file;
            Sb = sb;
            _walk = c =>
            {
                Walk(c);
                return false;
            };
        }

        public void PrepareNormalization()
        {
            _symbolsByID = new Dictionary<ulong, Symbol>();
            foreach (Symbol s in _ids.Keys) _symbolsByID[AstUtil.GetSymbolId(s)] = s;
            _nodesByID = new Dictionary<ulong, Node>();
            Visitor? walk = null;
            walk = n =>
            {
                _nodesByID[AstUtil.GetNodeId(n)] = n;
                n.ForEachChild(walk!);
                return false;
            };
            walk(_file);
            _queue.Clear();
            _queued.Clear();
        }

        // dump.go: normalizeName rewrites the two kinds of binder symbol names that embed process-global ids:
        //   "\xFE#<symbol id>@<name>"           private names: the class symbol id becomes its dump id "\xFE##<n>@<name>"
        //   "\xFE\"<module>\"pattern@<node id>"  pattern ambient modules with attributes: the node id becomes "<Kind>@<pos>"
        private string NormalizeName(string name)
        {
            if (_symbolsByID is null) return name;
            string prefix = AstUtil.InternalSymbolNamePrefix;
            if (name.StartsWith(prefix + "#", StringComparison.Ordinal))
            {
                string rest = name[(prefix.Length + 1)..];
                int at = rest.IndexOf('@');
                if (at > 0 && ulong.TryParse(rest.AsSpan(0, at), NumberStyles.None, CultureInfo.InvariantCulture, out ulong id))
                {
                    string r = "#?";
                    if (_symbolsByID.TryGetValue(id, out Symbol? s)) r = "#" + _ids[s].ToString(CultureInfo.InvariantCulture);
                    return prefix + "#" + r + rest[at..];
                }
            }
            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                const string Marker = "\"pattern@";
                int k = name.LastIndexOf(Marker, StringComparison.Ordinal);
                if (k >= 0 && ulong.TryParse(name.AsSpan(k + Marker.Length), NumberStyles.None, CultureInfo.InvariantCulture, out ulong id))
                {
                    string r = "?";
                    if (_nodesByID!.TryGetValue(id, out Node? n)) r = Ref(n);
                    return name[..(k + Marker.Length)] + r;
                }
            }
            return name;
        }

        private static string Ref(Node? n) => n is null ? "-" : KindName(n.Kind) + "@" + n.Pos().ToString(CultureInfo.InvariantCulture);

        private string SymRef(Symbol? s)
        {
            if (s is null) return "-";
            if (!_ids.TryGetValue(s, out int id))
            {
                id = _ids.Count + 1;
                _ids[s] = id;
            }
            if (_queued.Add(s)) _queue.Add(s);
            return "#" + id.ToString(CultureInfo.InvariantCulture);
        }

        private void Table(string indent, string title, SymbolTable? t)
        {
            int len = t.Len();
            if (len == 0) return;
            Sb.Append(indent).Append(title).Append(' ');
            AppendInt(Sb, len);
            Sb.Append('\n');
            for (int i = 0; i < len; i++)
            {
                Sb.Append(indent).Append("  ");
                Quote(Sb, NormalizeName(t!.KeyAt(i)), internalPrefix: true);
                Sb.Append(' ').Append(SymRef(t.SymbolAt(i))).Append('\n');
            }
        }

        private void Walk(Node n)
        {
            StringBuilder sb = Sb;
            bool header = false;
            void Line()
            {
                if (!header)
                {
                    header = true;
                    sb.Append("node ").Append(Ref(n)).Append('\n');
                }
            }
            if (_preBindFlags.TryGetValue(n, out NodeFlags old) && old != n.Flags)
            {
                Line();
                sb.Append("  flags ");
                AppendUInt(sb, (uint)old);
                sb.Append(" -> ");
                AppendUInt(sb, (uint)n.Flags);
                sb.Append('\n');
            }
            if (n.Symbol() is Symbol s)
            {
                Line();
                sb.Append("  symbol ").Append(SymRef(s)).Append('\n');
            }
            if (n.LocalSymbol() is Symbol ls)
            {
                Line();
                sb.Append("  localSymbol ").Append(SymRef(ls)).Append('\n');
            }
            if (n.LocalsContainerData() is not null)
            {
                SymbolTable? locals = n.Locals();
                if (locals.Len() > 0)
                {
                    Line();
                    Table("  ", "locals", locals);
                }
            }
            n.ForEachChild(_walk);
        }

        public void Dump(Dictionary<Node, NodeFlags> preBindFlags)
        {
            _preBindFlags = preBindFlags;
            StringBuilder sb = Sb;
            // Containers and declarations, in preorder (ForEachChild only; JSDoc subtrees are not bound
            // except through reparsed nodes, which are part of the main tree).
            Walk(_file);

            // Symbol details, in first-reference order (the queue grows while it is drained).
            for (int i = 0; i < _queue.Count; i++)
            {
                Symbol s = _queue[i];
                sb.Append("symbol #");
                AppendInt(sb, _ids[s]);
                sb.Append(' ');
                Quote(sb, NormalizeName(s.Name()), internalPrefix: true);
                sb.Append(" flags=");
                AppendUInt(sb, (uint)s.Flags());
                sb.Append('\n');
                sb.Append("  decls [");
                Node[]? decls = s.Declarations();
                if (decls is not null)
                {
                    for (int j = 0; j < decls.Length; j++)
                    {
                        if (j > 0) sb.Append(',');
                        sb.Append(Ref(decls[j]));
                    }
                }
                sb.Append("]\n");
                if (s.ValueDeclaration() is Node v) sb.Append("  value ").Append(Ref(v)).Append('\n');
                if (s.Parent() is Symbol p) sb.Append("  parent ").Append(SymRef(p)).Append('\n');
                if (s.ExportSymbol() is Symbol e) sb.Append("  exportSymbol ").Append(SymRef(e)).Append('\n');
                Table("  ", "members", s.Members());
                Table("  ", "exports", s.Exports());
            }

            Diagnostic[]? diags = _file.BindDiagnostics();
            int count = diags?.Length ?? 0;
            sb.Append("bind ");
            AppendInt(sb, count);
            sb.Append('\n');
            for (int i = 0; i < count; i++) WriteDiagnosticLine(sb, "  ", "", diags![i], _file);

            new FlowDumper(_file, sb).Dump();
        }
    }

    // dump.go: flowDumper — the flow graph part of the bind dump. First every node (preorder over ForEachChild) with a
    // non-null flow field, then every flow node reachable from those fields, in id order. Ids (@1, @2, ...) are
    // assigned on first reference, left to right: the node lines first, then the detail lines, which append newly
    // referenced flow nodes to the queue.
    private sealed class FlowDumper
    {
        private readonly SourceFile _file;
        private readonly StringBuilder _sb;
        private readonly Dictionary<FlowNode, int> _ids = new(ReferenceEqualityComparer.Instance);
        private readonly List<FlowNode> _queue = []; // flow nodes in id order
        private readonly StringBuilder _refs = new();
        private int _refCount;
        private readonly Visitor _walk;

        public FlowDumper(SourceFile file, StringBuilder sb)
        {
            _file = file;
            _sb = sb;
            _walk = c =>
            {
                Walk(c);
                return false;
            };
        }

        private static string NodeRef(Node? n) => n is null ? "-" : KindName(n.Kind) + "@" + n.Pos().ToString(CultureInfo.InvariantCulture);

        private void Ref(StringBuilder sb, FlowNode? n)
        {
            if (n is null)
            {
                sb.Append('-');
                return;
            }
            if (!_ids.TryGetValue(n, out int id))
            {
                id = _ids.Count + 1;
                _ids[n] = id;
                _queue.Add(n);
            }
            sb.Append('@');
            AppendInt(sb, id);
        }

        private void List(StringBuilder sb, FlowList? l)
        {
            sb.Append('[');
            for (bool first = true; l is not null; l = l.Next, first = false)
            {
                if (!first) sb.Append(',');
                Ref(sb, l.Flow);
            }
            sb.Append(']');
        }

        // binder.setReturnFlowNode: the four kinds that have a ReturnFlowNode field.
        private static FlowNode? ReturnFlowNode(Node n) => n.Kind switch
        {
            Kind.Constructor => n.AsConstructorDeclaration().ReturnFlowNode,
            Kind.FunctionDeclaration => n.AsFunctionDeclaration().ReturnFlowNode,
            Kind.FunctionExpression => n.AsFunctionExpression().ReturnFlowNode,
            Kind.ClassStaticBlockDeclaration => n.AsClassStaticBlockDeclaration().ReturnFlowNode,
            _ => null,
        };

        private void Walk(Node n)
        {
            FlowNode? flow = n.FlowNodeData()?.FlowNode;
            FlowNode? end = n.BodyData()?.EndFlowNode;
            FlowNode? ret = ReturnFlowNode(n);
            FlowNode? fall = n.CaseOrDefaultClauseData()?.FallthroughFlowNode;
            if (flow is not null || end is not null || ret is not null || fall is not null)
            {
                StringBuilder sb = _refs;
                _refCount++;
                sb.Append("  ").Append(NodeRef(n)).Append(' ');
                Ref(sb, flow);
                if (end is not null)
                {
                    sb.Append(" end=");
                    Ref(sb, end);
                }
                if (ret is not null)
                {
                    sb.Append(" return=");
                    Ref(sb, ret);
                }
                if (fall is not null)
                {
                    sb.Append(" fallthrough=");
                    Ref(sb, fall);
                }
                sb.Append('\n');
            }
            n.ForEachChild(_walk);
        }

        public void Dump()
        {
            Walk(_file);
            var details = new StringBuilder();
            for (int i = 0; i < _queue.Count; i++)
            {
                FlowNode n = _queue[i];
                details.Append('@');
                AppendInt(details, i + 1);
                details.Append(' ');
                AppendUInt(details, (uint)n.Flags);
                details.Append(' ');
                if (n.Node is null)
                {
                    details.Append('-');
                }
                else if ((n.Flags & FlowFlags.SwitchClause) != 0)
                {
                    FlowSwitchClauseData data = n.Node.AsFlowSwitchClauseData();
                    details.Append(NodeRef(data.SwitchStatement)).Append('/');
                    AppendInt(details, data.ClauseStart);
                    details.Append('-');
                    AppendInt(details, data.ClauseEnd);
                }
                else if ((n.Flags & FlowFlags.ReduceLabel) != 0)
                {
                    FlowReduceLabelData data = n.Node.AsFlowReduceLabelData();
                    details.Append("reduce:");
                    Ref(details, data.Target);
                    List(details, data.Antecedents);
                }
                else
                {
                    details.Append(NodeRef(n.Node));
                }
                details.Append(' ');
                Ref(details, n.Antecedent);
                if (n.Antecedents is not null)
                {
                    details.Append(' ');
                    List(details, n.Antecedents);
                }
                details.Append('\n');
            }
            _sb.Append("flow ");
            AppendInt(_sb, _refCount);
            _sb.Append(' ');
            AppendInt(_sb, _queue.Count);
            _sb.Append('\n');
            _sb.Append(_refs);
            _sb.Append(details);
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
