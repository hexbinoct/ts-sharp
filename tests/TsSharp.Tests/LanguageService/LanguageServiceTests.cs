using System;
using System.Collections.Generic;
using System.Linq;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.JsNum;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.LanguageServices.LsConv;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Printing;
using TsSharp.SourceMap;
using TsSharp.SpanMapping;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsMatch;
using TsSharp.Vfs.VfsTest;
using Xunit;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Kind = TsSharp.Ast.Kind;
using Segment = TsSharp.SpanMapping.Segment;
using WorkspaceFolder = TsSharp.LanguageServices.WorkspaceFolder;

namespace TsSharp.Tests.LanguageServices;

public sealed class LanguageServiceTests
{
    /// <summary>A host for one program over files in memory. Its preferences can be set.</summary>
    internal sealed class TestHost(Converters? converters, IFS? fs = null) : TsSharp.LanguageServices.Host
    {
        private readonly Dictionary<RootedFilePath, LSPLineMap?> lineMaps = [];
        private Converters? converters = converters;

        public UserPreferences Preferences = UserPreferences.Default;

        public CaseSensitivity CaseSensitivity() => fs?.CaseSensitivity() ?? global::TsSharp.TsPath.CaseSensitivity.CaseSensitive;

        public (string contents, bool ok) ReadFile(RootedFilePath path) => fs!.ReadFile(path);

        public Converters Converters() => converters ??= new Converters(PositionEncodingKind.UTF16, fileName =>
        {
            if (!lineMaps.TryGetValue(fileName, out var lineMap))
            {
                var (text, ok) = fs!.ReadFile(fileName);
                lineMaps.Add(fileName, lineMap = ok ? LsConvUtil.ComputeLSPLineStarts(text) : null);
            }
            return lineMap!;
        });

        public UserPreferences GetPreferences(string activeFile) => Preferences;

        public WorkspaceFolder[] GetWorkspaceFolders() => [];

        public ECMALineInfo? GetECMALineInfo(RootedFilePath fileName)
        {
            var (text, ok) = fs!.ReadFile(fileName);
            return ok ? SourceMapUtil.CreateECMALineInfo(text, CoreUtil.ComputeECMALineStarts(text)) : null;
        }

        public Registry? AutoImportRegistry() => null;

        public RootedFilePath[] ReadDirectory(RootedDirectoryPath path, string[]? extensions, string[]? excludes, string[]? includes, int depth) =>
            VfsMatchUtil.ReadDirectory(fs!, path, extensions, excludes, includes, depth);

        public string[] GetDirectories(RootedDirectoryPath path) => fs!.GetAccessibleEntries(path).Directories;

        public bool DirectoryExists(RootedDirectoryPath path) => fs!.DirectoryExists(path);

        public bool FileExists(RootedFilePath path) => fs!.FileExists(path);
    }

    private static readonly RootedDirectoryPath root = (RootedDirectoryPath)"/";

    internal static LanguageService create(CompilerOptions options, UserPreferences? preferences, params string[] namesAndTexts)
    {
        var files = new Dictionary<string, string>();
        for (int i = 0; i < namesAndTexts.Length; i += 2)
        {
            files.Add(namesAndTexts[i], namesAndTexts[i + 1]);
        }
        var fs = VfsTestUtil.FromMap(files, CaseSensitivity.CaseSensitive);
        RootedFilePath[] rootNames = [.. files.Keys.Where(name => CoreUtil.GetScriptKindFromFileName((RootedFilePath)name) != ScriptKind.Unknown).Select(name => (RootedFilePath)name)];
        options.NoLib = Tristate.TSTrue;
        var config = TsOptionsUtil.NewParsedCommandLine(options, rootNames, null, root, CaseSensitivity.CaseSensitive);
        var (program, err) = CompilerUtil.NewProgram(Context.Background, new ProgramOptions
        {
            Config = config,
            Host = CompilerUtil.NewCompilerHost(fs, (RootedDirectoryPath)"/lib", null, null, null),
        });
        Assert.Null(err);
        return new LanguageService(null!, program!, new TestHost(null, fs) { Preferences = preferences ?? UserPreferences.Default }, "");
    }

    private static (LanguageService, SourceFile) create(string text, string name = "/a.ts")
    {
        var l = create(new CompilerOptions(), null, name, text);
        return (l, l.GetProgram().GetSourceFile((RootedFilePath)name)!);
    }

    private static TsSharp.Lsp.LsProto.Diagnostic[] diagnose(LanguageService l, string uri)
    {
        var (response, err) = l.ProvideDiagnostics(Context.Background, (DocumentUri)uri);
        Assert.Null(err);
        return Assert.IsType<RelatedFullDocumentDiagnosticReport>(response.Value).Items;
    }

    private static string format(TsSharp.Lsp.LsProto.Diagnostic d) =>
        $"{d.Range.Start.Line}:{d.Range.Start.Character}-{d.Range.End.Line}:{d.Range.End.Character} {d.Severity} {d.Code!.Value.Value}";

    [Fact]
    public void DiagnosticsAreSyntacticSemanticAndSuggestions()
    {
        // The surrogate pair before the error counts as two units, U+2028 does not start a line.
        var l = create(new CompilerOptions(), null, "/a.ts", "/*\U0001F600\u2028*/ const a: string = 1;\r\nfunction f() { const unused = 1; }\nlet = ;", "/b.ts", "export {};");
        var items = diagnose(l, "file:///a.ts");
        Assert.Contains(items, d => format(d) == "0:14-0:15 Error 2322" && d.Message.Value!.ToString() == "Type 'number' is not assignable to type 'string'.");
        Assert.Contains(items, d => format(d).EndsWith(" Hint 6133", StringComparison.Ordinal) && d.Tags == null); // The client did not say that it knows tags.
        Assert.Contains(items, d => d.Range.Start.Line == 2 && d.Severity == DiagnosticSeverity.Error);
        Assert.Empty(diagnose(l, "file:///b.ts"));
    }

    [Fact]
    public void DiagnosticsCanBeDisabled()
    {
        var l = create(new CompilerOptions(), UserPreferences.Default with { ValidateEnabled = Tristate.TSFalse }, "/a.ts", "const a: string = 1;");
        Assert.Empty(diagnose(l, "file:///a.ts"));
    }

    [Fact]
    public void DiagnosticsOfAMissingFileThrow()
    {
        var l = create(new CompilerOptions(), null, "/a.ts", "");
        var e = Assert.Throws<InvalidOperationException>(() => l.ProvideDiagnostics(Context.Background, (DocumentUri)"file:///nope.ts"));
        Assert.Equal("file not found: /nope.ts", e.Message);
    }

    [Fact]
    public void DiagnosticsInSynthesizedCodeBecomeOne()
    {
        // The first 5 characters of the virtual text have no counterpart in the original.
        var (l, file) = create("a; b; c;");
        file.SetContentMapperInfo(new ContentMapperSourceFileInfo
        {
            OriginalText = "x\nc;",
            ContentMapper = "mapper",
            SpanMap = SpanMapUtil.New([new Segment { VirtualStart = 6, VirtualEnd = 8, OriginalStart = 2, OriginalEnd = 4, Kind = global::TsSharp.SpanMapping.Kind.Verbatim, Features = Feature.All }]),
        });
        TsSharp.Ast.Diagnostic at(int pos, Category category)
        {
            var d = AstUtil.NewDiagnostic(file, new TextRange(pos, pos + 1), Diagnostics.Cannot_find_name_0, "n");
            d.SetCategory(category);
            return d;
        }
        var first = at(0, Category.Suggestion);
        var second = at(3, Category.Warning);
        var mapped = at(6, Category.Error);
        Assert.True(isSynthesizedContentMappedDiagnostic(first));
        Assert.False(isSynthesizedContentMappedDiagnostic(mapped));

        var items = l.toLSPDiagnostics(Context.Background, [first, mapped, second]);
        Assert.Equal(2, items.Length);
        Assert.Equal(Diagnostics.Cannot_find_name_0.Code(), items[0].Code!.Value.Value);
        Assert.Equal(DiagnosticSeverity.Error, items[0].Severity);
        Assert.Equal(Diagnostics.Virtual_code_produced_by_the_content_mapper_0_has_problems_with_no_corresponding_location_in_this_file.Code(), items[1].Code!.Value.Value);
        Assert.Equal(DiagnosticSeverity.Warning, items[1].Severity);
        Assert.Equal(new Position(0, 0), items[1].Range.Start);
        Assert.Equal([first, second], aggregateSynthesizedDiagnostics(file, [first, second]).RelatedInformation());
    }

    [Fact]
    public void SymbolAtPosition()
    {
        var (l, _) = create("const abc: 1 = 1;");
        var ctx = Context.Background;
        var (symbol, err) = l.GetSymbolAtPosition(ctx, (RootedFilePath)"/a.ts", 7);
        Assert.Null(err);
        Assert.Equal("abc", symbol!.Name());
        Assert.Same(symbol, l.GetSymbolAtLocation(ctx, symbol.ValueDeclaration()!.Name()!));
        Assert.NotNull(l.GetTypeOfSymbol(ctx, symbol));

        (symbol, err) = l.GetSymbolAtPosition(ctx, (RootedFilePath)"/b.ts", 7);
        Assert.Null(symbol);
        Assert.True(GoErrors.Is(err, ErrNoSourceFile));
        Assert.Equal("source file not found: /b.ts", err!.Message);
    }

    [Fact]
    public void AutoImportsAreNotPreparedWithoutARegistry()
    {
        var (l, file) = create("");
        var (view, err) = l.getPreparedAutoImportView(file, null!);
        Assert.Null(view);
        Assert.Same(ErrNeedsAutoImports, err);
    }

    [Fact]
    public void DirectoriesOfTheHost()
    {
        var l = create(new CompilerOptions(), null, "/p/a.ts", "", "/p/q/b.ts", "", "/p/q/c.md", "");
        Assert.True(l.DirectoryExists((RootedDirectoryPath)"/p"));
        Assert.False(l.DirectoryExists((RootedDirectoryPath)"/x"));
        Assert.Equal(["q"], l.GetDirectories((RootedDirectoryPath)"/p"));
        Assert.Equal(["/p/a.ts", "/p/q/b.ts"], l.ReadDirectory((RootedDirectoryPath)"/p", [".ts"], ["**/*"]).Select(p => p.AsString()));
    }

    // The map says: generated 0:21 is source 0:13, generated 0:22 is source 0:14.
    private const string declarationText = "export declare const x = 1;\n//# sourceMappingURL=a.d.ts.map";
    private const string sourceText = "export const x = 1;\n";
    private const string mapText = """{"version":3,"file":"a.d.ts","sourceRoot":"","sources":["../src/a.ts"],"names":[],"mappings":"AAAA,qBAAa,CAAC,IAAI,CAAC"}""";

    [Fact]
    public void LocationsInDeclarationsAreMappedToTheirSource()
    {
        var l = create(new CompilerOptions(), null, "/out/a.d.ts", declarationText, "/out/a.d.ts.map", mapText, "/src/a.ts", sourceText);
        var file = l.GetProgram().GetSourceFile((RootedFilePath)"/out/a.d.ts")!;
        var (location, _) = l.sourceFileRangeToLSPLocation(file, new TextRange(21, 22));
        Assert.Equal("file:///src/a.ts", location.Uri.ToString());
        Assert.Equal((0u, 13u, 0u, 14u), (location.Range.Start.Line, location.Range.Start.Character, location.Range.End.Line, location.Range.End.Character));

        // A file that is not a declaration stays where it is.
        (location, _) = l.sourceFileRangeToLSPLocation(l.GetProgram().GetSourceFile((RootedFilePath)"/src/a.ts")!, new TextRange(13, 14));
        Assert.Equal("file:///src/a.ts", location.Uri.ToString());
        Assert.Equal(13u, location.Range.Start.Character);
    }

    [Fact]
    public void LocationsInDeclarationsWithoutTheirSourceStay()
    {
        var l = create(new CompilerOptions(), null, "/out/a.d.ts", declarationText, "/out/a.d.ts.map", mapText);
        var (location, _) = l.getMappedLocation((RootedFilePath)"/out/a.d.ts", new TextRange(21, 22));
        Assert.Equal("file:///out/a.d.ts", location.Uri.ToString());
        Assert.Equal(21u, location.Range.Start.Character);
    }

    [Fact]
    public void GeneratedPositionOfASource()
    {
        var l = create(new CompilerOptions { OutDir = (RootedDirectoryPath)"/out", RootDir = (RootedDirectoryPath)"/src", Declaration = Tristate.TSTrue }, null, "/src/a.ts", sourceText, "/out/a.d.ts.map", mapText, "/out/a.d.ts", declarationText);
        var generated = l.tryGetGeneratedPosition((RootedFilePath)"/src/a.ts", 13);
        Assert.Equal(new DocumentPosition((RootedFilePath)"/out/a.d.ts", 21), generated);
        Assert.Null(l.tryGetGeneratedPosition((RootedFilePath)"/out/a.d.ts", 21));
        Assert.Null(l.tryGetGeneratedPosition((RootedFilePath)"/src/unknown.ts", 13));
    }

    [Fact]
    public void DisplayPartsAreClassified()
    {
        var w = new displayPartsWriter(vsCapability: true);
        Assert.False(w.HasTrailingWhitespace());
        w.WriteKeyword("const");
        w.WriteSpace(" ");
        Assert.True(w.HasTrailingWhitespace());
        w.WriteSymbol("x", null);
        w.WriteKeyword("");
        w.WriteLine();
        var other = new displayPartsWriter(vsCapability: true);
        other.WriteClassified("T", ClassificationTypeName.TypeParameterName);
        w.WriteFrom(other);
        Assert.False(w.HasTrailingWhitespace());
        Assert.Equal("const x T", w.String());
        Assert.Equal(9, w.GetTextPos());
        Assert.Equal(
            [("keyword", "const"), ("whitespace", " "), ("text", "x"), ("whitespace", " "), ("type parameter name", "T")],
            w.GetRuns().Select(r => (r.ClassificationTypeName, r.Text)));
        w.Clear();
        Assert.Equal("", w.String());
        Assert.Empty(w.GetRuns());

        var plain = new displayPartsWriter(vsCapability: false);
        plain.WriteFrom(w);
        plain.WriteOperator("+");
        Assert.Equal("+", plain.String());
        Assert.Empty(plain.GetRuns());
    }

    [Theory]
    [InlineData("a\"b'c", false, "a\\\"b'c")]
    [InlineData("a\"b'c", true, "a\"b\\'c")]
    [InlineData("a\\b\n\u2028\u2029", false, "a\\\\b\\n\\u2028\\u2029")]
    [InlineData("", false, "")]
    public void EscapeJSONString(string text, bool single, string expected) =>
        Assert.Equal(expected, escapeJSONString(text, single ? QuoteChar.SingleQuote : QuoteChar.DoubleQuote));

    // Not theory data, since attributes hold UTF-8, which cannot carry these.
    [Fact]
    public void EscapeJSONStringWithLoneSurrogates()
    {
        Assert.Equal("x\\ud83d", escapeJSONString("x\ud83d", QuoteChar.DoubleQuote));
        Assert.Equal("\\ude00x\ud83d\ude00", escapeJSONString("\ude00x\ud83d\ude00", QuoteChar.DoubleQuote));
        Assert.Equal("\\ud83d\\ud83d", escapeJSONString("\ud83d\ud83d", QuoteChar.DoubleQuote));
    }

    [Theory]
    [InlineData("/**/export default foo;", false, "foo")]
    [InlineData("/**/import * as ns from 'm';", false, "ns")]
    [InlineData("/**/import { a as b } from 'm';", true, "b")]
    [InlineData("/**/import { a, b } from 'm';", false, "import")]
    [InlineData("/**/import 'm';", false, "'m'")]
    [InlineData("/**/import { a, b } from 'm';", true, "import")]
    [InlineData("class A /**/extends B {}", false, "B")]
    [InlineData("/**/new (foo as any)();", false, "foo")]
    [InlineData("/**/new foo();", true, "new")]
    [InlineData("/**/export class C {}", false, "C")]
    [InlineData("/**/var x = 1;", false, "x")]
    [InlineData("/**/var x = 1, y;", false, "var")]
    public void AdjustedLocation(string text, bool forRename, string expected)
    {
        var (_, file) = create(text);
        var node = getAdjustedLocation(AstNavUtil.GetTouchingPropertyName(file, text.IndexOf("/**/", StringComparison.Ordinal) + 4), forRename, file);
        Assert.Equal(expected, file.Text()[AstNavUtil.GetStartOfNode(node, file, false)..node.End()]);
    }

    [Fact]
    public void ChildrenIncludeTokens()
    {
        var (_, file) = create("f(a, 1);");
        var call = file.Statements.Nodes[0].Expression();
        Assert.Equal(
            [Kind.Identifier, Kind.OpenParenToken, Kind.Identifier, Kind.CommaToken, Kind.NumericLiteral, Kind.CloseParenToken],
            getChildrenFromNonJSDocNode(call, file).Select(n => n.Kind));
        Assert.Empty(getChildrenFromNonJSDocNode(call.Expression(), file));
        Assert.Equal((2, 6), (findContainingList(call.Arguments()[1], file).Pos(), findContainingList(call.Arguments()[1], file).End()));
    }

    [Fact]
    public void ValuesOfCaseClauses()
    {
        var (l, file) = create("enum E { A = 'e', B = 7 } declare const x: any; switch (x) { case 'a': case 1: case 0x10n: case E.A: case (E.B): case 0/0: default: }");
        var (checker, done) = l.GetProgram().GetTypeCheckerForFile(Context.Background, file);
        try
        {
            var clauses = file.Statements.Nodes[^1].AsSwitchStatement().CaseBlock.AsCaseBlock().Clauses.Nodes;
            var tracker = new caseClauseTracker(checker, clauses);
            Assert.True(tracker.hasValue("a"));
            Assert.True(tracker.hasValue("e"));
            Assert.False(tracker.hasValue("b"));
            Assert.True(tracker.hasValue(new Number(1)));
            Assert.False(tracker.hasValue(new Number(2)));
            Assert.True(tracker.hasValue(JsNumUtil.ParseValidBigInt("16n")));
            tracker.addValue(new Number(double.NaN));
            Assert.False(tracker.hasValue(new Number(double.NaN)));
            Assert.Throws<InvalidOperationException>(() => tracker.hasValue(true));
        }
        finally
        {
            done();
        }
    }
}
