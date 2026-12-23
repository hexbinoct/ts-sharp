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
}
