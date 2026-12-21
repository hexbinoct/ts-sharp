// Checks the generated Kind enum against the Go reference (tsc/internal/ast/kind_generated.go and
// kind_stringer_generated.go), parsed at test time.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using TsSharp.Ast;
using Xunit;

namespace TsSharp.Tests.Ast;

public partial class KindTests
{
    internal static string AstFile(string name)
    {
        var root = ReferencePaths.TypeScriptRoot();
        var path = root is null ? null : Path.Combine(root, "tsc", "internal", "ast", name);
        if (path is null || !File.Exists(path))
        {
            Assert.Skip($"reference file tsc/internal/ast/{name} not found (external/TypeScript checkout missing)");
        }
        return path;
    }

    /// <summary>Parses the Go const block of kind_generated.go into name → value (markers resolved).</summary>
    private static Dictionary<string, int> GoKinds()
    {
        var text = File.ReadAllText(AstFile("kind_generated.go"));
        var block = text[text.IndexOf("const (", StringComparison.Ordinal)..];
        block = block[..block.IndexOf("\n)", StringComparison.Ordinal)];
        var values = new Dictionary<string, int>();
        var iota = 0;
        foreach (var raw in block.Split('\n'))
        {
            var line = raw.Trim();
            var comment = line.IndexOf("//", StringComparison.Ordinal);
            if (comment >= 0) line = line[..comment].Trim();
            if (line.Length == 0 || line == "const (") continue;
            var m = KindLine().Match(line);
            Assert.True(m.Success, "unexpected line: " + line);
            var name = m.Groups[1].Value;
            var rhs = m.Groups[2].Success ? m.Groups[2].Value.Trim() : "iota";
            values[name] = rhs == "iota" ? iota++ : values[rhs];
        }
        return values;
    }

    [GeneratedRegex(@"^(Kind\w+)(?:\s+Kind)?(?:\s*=\s*(.+))?$")]
    private static partial Regex KindLine();

    [Fact]
    public void KindValuesEqualGo()
    {
        var go = GoKinds();
        Assert.True(go.Count > 380, "parsed too few kinds");
        foreach (var (goName, value) in go)
        {
            var csName = goName["Kind".Length..];
            Assert.True(Enum.TryParse<Kind>(csName, out var kind), $"Kind.{csName} missing");
            Assert.Equal(value, (int)kind);
        }
        Assert.Equal((int)Kind.Count, go["KindCount"]);
        // Every C# enum member (except the two flow kinds Go declares in flow.go) exists in Go.
        foreach (var name in Enum.GetNames<Kind>())
        {
            if (name is "kindFlowSwitchClauseData" or "kindFlowReduceLabelData") continue;
            Assert.True(go.ContainsKey("Kind" + name), $"Kind.{name} not in Go");
        }
        // Go: kindFlowSwitchClauseData Kind = KindCount + 1 + iota
        Assert.Equal((int)Kind.Count + 1, (int)Kind.kindFlowSwitchClauseData);
        Assert.Equal((int)Kind.Count + 2, (int)Kind.kindFlowReduceLabelData);
    }

    [Fact]
    public void KindStringMatchesGoStringer()
    {
        var text = File.ReadAllText(AstFile("kind_stringer_generated.go"));
        var names = Regex.Match(text, "const _Kind_name = \"([^\"]*)\"").Groups[1].Value;
        var indexText = Regex.Match(text, @"var _Kind_index = \[\.\.\.\]uint16\{([^}]*)\}").Groups[1].Value;
        var index = Array.ConvertAll(indexText.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), int.Parse);
        Assert.Equal((int)Kind.kindFlowReduceLabelData + 2, index.Length);
        for (var i = 0; i < index.Length - 1; i++)
        {
            Assert.Equal(names[index[i]..index[i + 1]], ((Kind)i).String());
        }
        Assert.Equal("Kind(-1)", ((Kind)(-1)).String());
        Assert.Equal("Kind(354)", ((Kind)354).String());
        // Markers print as the element they alias (Go has a single name per value).
        Assert.Equal("KindUnknown", Kind.FirstToken.String());
        Assert.Equal("KindSourceKeyword", Kind.LastKeyword.String());
    }

    [Fact]
    public void KindGuards()
    {
        Assert.True(AstUtil.IsTokenKind(Kind.Identifier));
        Assert.False(AstUtil.IsTokenKind(Kind.QualifiedName));
        Assert.True(AstUtil.IsKeywordKind(Kind.BreakKeyword));
        Assert.True(AstUtil.IsKeywordKind(Kind.SourceKeyword));
        Assert.False(AstUtil.IsKeywordKind(Kind.Identifier));
        Assert.True(AstUtil.IsModifierKind(Kind.StaticKeyword));
        Assert.False(AstUtil.IsModifierKind(Kind.ClassKeyword));
        Assert.True(AstUtil.IsAssignmentOperator(Kind.QuestionQuestionEqualsToken));
        Assert.True(AstUtil.IsBinaryOperator(Kind.CommaToken));
        Assert.True(AstUtil.IsJSDocNodeKind(Kind.JSDocImportTag));
        Assert.True(AstUtil.IsJSDocKind(Kind.JSDoc)); // hand-written utilities.go version (node kinds)
        Assert.True(AstUtil.IsLiteralKind(Kind.NoSubstitutionTemplateLiteral));
        Assert.False(AstUtil.IsLiteralKind(Kind.TemplateHead));
        Assert.True(AstUtil.IsPseudoLiteralKind(Kind.TemplateHead));
    }
}
