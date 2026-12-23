using TsSharp.Core;
using TsSharp.LanguageServices;
using TsSharp.Lsp.LsProto;
using TsSharp.TsPath;
using Xunit;
using static TsSharp.LanguageServices.LanguageServiceUtil;

namespace TsSharp.Tests.LanguageServices;

/// <summary>Ported from tsc/internal/ls/string_completions_test.go.</summary>
public sealed class CompletionsTests
{
    /// <summary>
    /// The Kelvin sign folds to 'k', so both paths match without regard to case, but in UTF-8 the prefix is longer than the
    /// path. The prefix must be cut off by characters.
    /// </summary>
    [Fact]
    public void TryRemoveDirectoryPrefixCaseFoldingShrinksPrefix() =>
        Assert.Equal("x.ts", tryRemoveDirectoryPrefix("/a/kkkk/x.ts", "/a/\u212A\u212A\u212A\u212A", CaseSensitivity.CaseInsensitive));

    /// <summary>A candidate signature without parameters: Go's nil slice, our null.</summary>
    [Fact]
    public void StringArgumentWithAnOverloadWithoutParameters()
    {
        const string text = "declare function f(): void;\ndeclare function f(x: \"a\" | \"b\"): void;\nf(\"\");\n";
        LanguageService service = LanguageServiceTests.create(new CompilerOptions(), null, "/a.ts", text);

        var (response, error) = service.ProvideCompletion(Context.Background, new DocumentUri("file:///a.ts"), new Position { Line = 2, Character = 3 }, null);

        Assert.Null(error);
        Assert.Equal(["a", "b"], System.Array.ConvertAll(response.List!.Items, static item => item.Label));
    }
}
