// Ported from TypeScript v7.1.2: tsc/internal/ast/diagnostic_test.go
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.Ast;

public class AstDiagnosticTests
{
    [Fact]
    public void DiagnosticsCollectionDeduplicatesExactDiagnosticsOnAdd()
    {
        var collection = new DiagnosticsCollection();
        var first = AstUtil.NewCompilerDiagnostic(Diagnostics.Cannot_find_name_0, "x")
            .AddRelatedInfo(AstUtil.NewCompilerDiagnostic(Diagnostics.X_0_is_declared_here, "first"));
        var second = AstUtil.NewCompilerDiagnostic(Diagnostics.Cannot_find_name_0, "x")
            .AddRelatedInfo(AstUtil.NewCompilerDiagnostic(Diagnostics.X_0_is_declared_here, "first"));
        var different = AstUtil.NewCompilerDiagnostic(Diagnostics.Cannot_find_name_0, "x")
            .AddRelatedInfo(AstUtil.NewCompilerDiagnostic(Diagnostics.X_0_is_declared_here, "second"));

        Assert.Same(first, collection.Add(first));
        var canonical = collection.Add(second);
        Assert.Same(first, canonical);
        Assert.Same(different, collection.Add(different));

        canonical.AddRelatedInfo(AstUtil.NewCompilerDiagnostic(Diagnostics.X_0_is_declared_here, "third"));
        var collected = collection.GetGlobalDiagnostics();
        Assert.Equal(2, collected.Length);
        Assert.Equal(2, first.RelatedInformation().Count);
    }

    [Fact]
    public void DiagnosticsCollectionPreservesDistinctAdHocMessages()
    {
        var collection = new DiagnosticsCollection();
        collection.Add(AstUtil.NewCompilerDiagnostic(DiagnosticsUtil.NewAdHocMessage("first")));
        collection.Add(AstUtil.NewCompilerDiagnostic(DiagnosticsUtil.NewAdHocMessage("second")));
        Assert.Equal(2, collection.GetGlobalDiagnostics().Length);
    }

    private static SourceFile FileNamed(string name)
    {
        var options = new SourceFileParseOptions { FileName = (RootedFilePath)name, PathKey = (PathKey)name };
        return new NodeFactory().NewSourceFile(options, "", new NodeFactory().NewNodeList(null), null).AsSourceFile();
    }

    [Fact]
    public void DiagnosticsCollectionGetsDiagnosticsForEquivalentSourceFile()
    {
        var diagnosticFile = FileNamed("/src/file.ts");
        var requestedFile = FileNamed("/src/file.ts");
        var diagnostic = AstUtil.NewDiagnostic(diagnosticFile, default, Diagnostics.Cannot_find_name_0, "x");

        var collection = new DiagnosticsCollection();
        collection.Add(diagnostic);

        var collected = collection.GetDiagnosticsForFile(requestedFile);
        Assert.Single(collected);
        Assert.Same(diagnostic, collected[0]);
        Assert.Same(diagnostic, collection.Lookup(AstUtil.NewDiagnostic(requestedFile, default, Diagnostics.Cannot_find_name_0, "x")));
    }

    [Fact]
    public void ExternalDiagnosticIdentity()
    {
        var file = FileNamed("/src/file.vue");
        var loc = CoreUtil.NewTextRange(1, 2);
        var first = AstUtil.NewExternalDiagnostic(file, loc, "mapper-a", Category.Error, 0, "first");
        Diagnostic[] diagnostics =
        [
            first,
            AstUtil.NewExternalDiagnostic(file, loc, "mapper-a", Category.Error, 0, "second"),
            AstUtil.NewExternalDiagnostic(file, loc, "mapper-b", Category.Error, 0, "first"),
            AstUtil.NewExternalDiagnostic(file, loc, "mapper-a", Category.Warning, 0, "first"),
        ];

        var collection = new DiagnosticsCollection();
        foreach (var diagnostic in diagnostics)
        {
            Assert.True(!AstUtil.EqualDiagnosticsNoRelatedInfo(first, diagnostic) || diagnostic == first);
            Assert.True(AstUtil.CompareDiagnostics(first, diagnostic) != 0 || diagnostic == first);
            collection.Add(diagnostic);
        }
        Assert.Equal(diagnostics.Length, collection.GetDiagnostics().Length);
    }

    [Fact]
    public void DiagnosticMessageFormatting()
    {
        var d = AstUtil.NewCompilerDiagnostic(Diagnostics.X_0_expected, ")");
        Assert.Equal(1005, d.Code());
        Assert.Equal(Category.Error, d.Category());
        Assert.Equal("_0_expected_1005", d.MessageKey());
        Assert.Equal([")"], d.MessageArgs());
        Assert.Equal("')' expected.", d.ToString());
        Assert.Equal("')' expected.", d.Localize(TsSharp.Localization.Locale.Default));
        var chain = AstUtil.NewDiagnosticChain(d, Diagnostics.Cannot_find_name_0, "y");
        Assert.Same(d, chain.MessageChain()[0]);
        Assert.Equal("Cannot find name 'y'.", chain.ToString());
        Assert.Equal(-1, d.Pos());
    }

    [Fact]
    public void CompareDiagnosticsOrdersByFileThenPosition()
    {
        var a = FileNamed("/a.ts");
        var b = FileNamed("/b.ts");
        var d1 = AstUtil.NewDiagnostic(b, CoreUtil.NewTextRange(0, 1), Diagnostics.Identifier_expected);
        var d2 = AstUtil.NewDiagnostic(a, CoreUtil.NewTextRange(5, 6), Diagnostics.Identifier_expected);
        var d3 = AstUtil.NewDiagnostic(a, CoreUtil.NewTextRange(1, 2), Diagnostics.Identifier_expected);
        var collection = new DiagnosticsCollection();
        collection.Add(d1);
        collection.Add(d2);
        collection.Add(d3);
        Assert.Equal([d3, d2, d1], collection.GetDiagnostics());
        Assert.True(AstUtil.compareStringsGo("\uFFFF", "\U0001F600") < 0); // code-point order, not UTF-16 order
    }
}
