// Ported from TypeScript v7.1.2: tsc/internal/ls/lsutil/userpreferences_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Reflection;
using TsSharp.Core;
using TsSharp.Json;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.ModuleSpecifiers;
using TsSharp.TsPath;
using Xunit;
using UserPreferences = TsSharp.LanguageServices.LsUtil.UserPreferences;

namespace TsSharp.Tests.LanguageServices;

public sealed class UserPreferencesTests
{
    private static Dictionary<string, object?> Config(string json)
    {
        Assert.Null(JsonUtil.Unmarshal(json, out object? value));
        return Assert.IsType<Dictionary<string, object?>>(value);
    }

    /// <summary>Go: assert.DeepEqual. Records compare arrays by reference, so those are compared apart.</summary>
    private static void AssertEqual(UserPreferences expected, UserPreferences actual)
    {
        Assert.Equal(expected.AutoImportFileExcludePatterns, actual.AutoImportFileExcludePatterns);
        Assert.Equal(expected.AutoImportSpecifierExcludeRegexes, actual.AutoImportSpecifierExcludeRegexes);
        Assert.Equal(WithoutArrays(expected), WithoutArrays(actual));

        static UserPreferences WithoutArrays(UserPreferences p) => p with { AutoImportFileExcludePatterns = null, AutoImportSpecifierExcludeRegexes = null };
    }

    public static TheoryData<string, string, Func<UserPreferences, UserPreferences>> EdgeCases => new()
    {
        {
            "null raw values leave preferences unchanged",
            """{"quotePreference": null, "maximumHoverLength": null, "includeCompletionsForModuleExports": null}""",
            p => p
        },
        {
            "invalid boolean becomes unknown",
            """{"includeCompletionsForModuleExports": "invalid"}""",
            p => p with { CompletionPreferences = p.CompletionPreferences with { IncludeCompletionsForModuleExports = Tristate.TSUnknown } }
        },
        {
            "case-insensitive enums",
            """
            {
                "quotePreference": "SINGLE", "jsxAttributeCompletionStyle": "BRACES",
                "organizeImportsCaseFirst": "LOWER", "includeInlayParameterNameHints": "ALL",
                "organizeImportsTypeOrder": "FIRST", "workspaceSymbolsScope": "CURRENTPROJECT",
                "indentStyle": "BLOCK"
            }
            """,
            p => p with
            {
                QuotePreference = QuotePreference.Single,
                CompletionPreferences = p.CompletionPreferences with { JsxAttributeCompletionStyle = JsxAttributeCompletionStyle.Braces },
                OrganizeImportsCaseFirst = OrganizeImportsCaseFirst.Lower,
                InlayHintsPreferences = p.InlayHintsPreferences with { IncludeInlayParameterNameHints = IncludeInlayParameterNameHints.All },
                OrganizeImportsTypeOrder = OrganizeImportsTypeOrder.First,
                WorkspaceSymbolsScope = WorkspaceSymbolsScope.CurrentProject,
                FormatCodeSettings = p.FormatCodeSettings with { IndentStyle = IndentStyle.Block },
            }
        },
        { "present null primary path prevents fallback", """{"suggest": {"jsdoc": {"enabled": null}, "completeJSDocs": false}}""", p => p },
        {
            "null case sensitivity becomes unknown",
            """{"preferences": {"organizeImports": {"caseSensitivity": null}}}""",
            p => p with { OrganizeImportsIgnoreCase = Tristate.TSUnknown }
        },
        {
            "numeric conversion and array filtering",
            """{"maximumHoverLength": 9.8, "autoImportFileExcludePatterns": ["first", false, 3, "second"]}""",
            p => p with { MaximumHoverLength = 9, AutoImportFileExcludePatterns = ["first", "second"] }
        },
        { "empty array is not nil", """{"autoImportFileExcludePatterns": []}""", p => p with { AutoImportFileExcludePatterns = [] } },
        {
            "invalid module specifier preference uses its default",
            """{"importModuleSpecifierPreference": true}""",
            p => p with { ImportModuleSpecifierPreference = ImportModuleSpecifierPreference.Shortest }
        },
        // Not in the Go test.
        { "invalid number is ignored", """{"maximumHoverLength": "9", "tabSize": true}""", p => p },
        { "an unknown quote preference is none", """{"quotePreference": "x"}""", p => p with { QuotePreference = QuotePreference.Unknown } },
        { "a custom config file name is a name", """{"customConfigFileName": "a/b.json"}""", p => p },
        { "a custom config file name is trimmed", """{"customConfigFileName": " b.json\n"}""", p => p with { CustomConfigFileName = "b.json" } },
        { "a path through something else than an object", """{"preferences": {"organizeImports": "x"}, "suggest": 1}""", p => p },
    };

    [Theory]
    [MemberData(nameof(EdgeCases))]
    public void ParsingEdgeCases(string name, string config, Func<UserPreferences, UserPreferences> expected)
    {
        _ = name;
        UserPreferences preferences = UserPreferences.Default with
        {
            QuotePreference = QuotePreference.Double,
            MaximumHoverLength = 17,
            OrganizeImportsIgnoreCase = Tristate.TSTrue,
        };
        AssertEqual(expected(preferences), preferences.withConfig(Config(config)));
    }

    /// <summary>Every preference set, to something that is not its default.</summary>
    private static T FillNonZeroValues<T>()
        where T : new() => (T)FillNonZeroValues(typeof(T));

    private static object FillNonZeroValues(Type type)
    {
        object result = Activator.CreateInstance(type)!;
        foreach (PropertyInfo property in type.GetProperties())
        {
            if (!property.CanWrite)
            {
                continue;
            }
            Type t = property.PropertyType;
            property.SetValue(result, property.Name switch
            {
                nameof(UserPreferences.ImportModuleSpecifierPreference) => ImportModuleSpecifierPreference.Relative,
                nameof(UserPreferences.ImportModuleSpecifierEnding) => ImportModuleSpecifierEndingPreference.Js,
                _ when t == typeof(bool) => true,
                _ when t == typeof(int) => 1,
                _ when t == typeof(string) => "test",
                _ when t == typeof(string[]) => new[] { "test" },
                _ when t == typeof(Tristate) => Tristate.TSTrue,
                _ when t.IsEnum => Enum.ToObject(t, 1),
                _ => FillNonZeroValues(t),
            });
        }
        return result;
    }

    [Fact]
    public void Roundtrip()
    {
        var original = FillNonZeroValues<UserPreferences>();
        (string json, Exception? err) = JsonUtil.Marshal(original.ToConfig());
        Assert.Null(err);
        AssertEqual(original, UserPreferences.FromConfig(Config(json)));
        AssertEqual(original, new UserPreferences().withConfig(Config(json)));
        AssertEqual(original, new UserPreferences().withConfig(original.ToConfig()));
    }

    /// <summary>What Go writes for the same values (json.Marshal of the preferences in its round trip test).</summary>
    [Fact]
    public void Defaults_Json()
    {
        (string json, _) = JsonUtil.Marshal(UserPreferences.Default.ToConfig());
        Assert.Equal(GoDefaultsJson, json);
        (json, _) = JsonUtil.Marshal(new UserPreferences().ToConfig());
        Assert.Equal("""{"preferences":{"organizeImports":{"caseFirst":"default","sort":"auto","typeOrder":"auto","unicodeCollation":"ordinal"}},"unstable":{"preferGoToSourceDefinition":false}}""", json);
    }

    private const string GoDefaultsJson = """{"autoClosingTags":{"enabled":true},"format":{"convertTabsToSpaces":true,"enabled":true,"indentSize":4,"indentStyle":"smart","indentSwitchCase":true,"insertSpaceAfterCommaDelimiter":true,"insertSpaceAfterConstructor":false,"insertSpaceAfterFunctionKeywordForAnonymousFunctions":false,"insertSpaceAfterKeywordsInControlFlowStatements":true,"insertSpaceAfterOpeningAndBeforeClosingJsxExpressionBraces":false,"insertSpaceAfterOpeningAndBeforeClosingNonemptyBraces":true,"insertSpaceAfterOpeningAndBeforeClosingNonemptyBrackets":false,"insertSpaceAfterOpeningAndBeforeClosingNonemptyParenthesis":false,"insertSpaceAfterOpeningAndBeforeClosingTemplateStringBraces":false,"insertSpaceAfterSemicolonInForStatements":true,"insertSpaceBeforeAndAfterBinaryOperators":true,"insertSpaceBeforeFunctionParenthesis":false,"newLineCharacter":"\n","placeOpenBraceOnNewLineForControlBlocks":false,"placeOpenBraceOnNewLineForFunctions":false,"semicolons":"ignore","tabSize":4,"trimTrailingWhitespace":true},"preferences":{"organizeImports":{"caseFirst":"default","sort":"auto","typeOrder":"auto","unicodeCollation":"ordinal"}},"reportStyleChecksAsWarnings":true,"suggest":{"autoImports":true,"includeCompletionsForImportStatements":true,"jsdoc":{"enabled":true,"generateReturns":true}},"unstable":{"allowRenameOfImportPath":true,"disableLineTextInReferences":true,"displayPartsForJSDoc":true,"preferGoToSourceDefinition":false,"provideRefactorNotApplicableReason":true},"validate":{"enabled":true},"workspaceSymbols":{"excludeLibrarySymbols":true,"scope":"allOpenProjects"}}""";

    [Fact]
    public void Serialize()
    {
        Dictionary<string, object?> config = new UserPreferences
        {
            QuotePreference = QuotePreference.Single,
            DisableSuggestions = Tristate.TSTrue,
            DisplayPartsForJSDoc = Tristate.TSTrue,
            InlayHintsPreferences = new InlayHintsPreferences
            {
                IncludeInlayParameterNameHints = IncludeInlayParameterNameHints.All,
                IncludeInlayParameterNameHintsWhenArgumentMatchesName = Tristate.TSTrue,
            },
        }.ToConfig();
        Assert.Equal("single", Section(config, "preferences")["quoteStyle"]);
        Assert.Equal(true, Section(config, "unstable")["disableSuggestions"]);
        Assert.Equal(true, Section(config, "unstable")["displayPartsForJSDoc"]);
        Dictionary<string, object?> parameterNames = Section(Section(config, "inlayHints"), "parameterNames");
        Assert.Equal("all", parameterNames["enabled"]);
        Assert.Equal(false, parameterNames["suppressWhenArgumentMatchesName"]); // inverted

        static Dictionary<string, object?> Section(Dictionary<string, object?> config, string name) =>
            Assert.IsType<Dictionary<string, object?>>(config[name]);
    }

    public static TheoryData<string, string, UserPreferences> Unstable => new()
    {
        {
            "unstable fields with correct casing",
            """{"unstable": {"disableSuggestions": true, "maximumHoverLength": 100, "allowRenameOfImportPath": true}}""",
            new() { DisableSuggestions = Tristate.TSTrue, MaximumHoverLength = 100, AllowRenameOfImportPath = Tristate.TSTrue }
        },
        {
            "nested preferences path",
            """{"preferences": {"quoteStyle": "single", "useAliasesForRenames": true}}""",
            new() { QuotePreference = QuotePreference.Single, ProvidePrefixAndSuffixTextForRename = Tristate.TSTrue }
        },
        {
            "suggest section",
            """{"suggest": {"autoImports": false, "includeCompletionsForImportStatements": true}}""",
            new()
            {
                CompletionPreferences = new()
                {
                    IncludeCompletionsForModuleExports = Tristate.TSFalse,
                    IncludeCompletionsForImportStatements = Tristate.TSTrue,
                },
            }
        },
        {
            "inlayHints with invert",
            """{"inlayHints": {"parameterNames": {"enabled": "all", "suppressWhenArgumentMatchesName": true}}}""",
            new()
            {
                InlayHintsPreferences = new()
                {
                    IncludeInlayParameterNameHints = IncludeInlayParameterNameHints.All,
                    IncludeInlayParameterNameHintsWhenArgumentMatchesName = Tristate.TSFalse, // inverted
                },
            }
        },
        {
            "mixed config",
            """
            {
                "unstable": {"displayPartsForJSDoc": true},
                "preferences": {"importModuleSpecifier": "relative"},
                "workspaceSymbols": {"excludeLibrarySymbols": true, "scope": "currentProject"}
            }
            """,
            new()
            {
                DisplayPartsForJSDoc = Tristate.TSTrue,
                ImportModuleSpecifierPreference = ImportModuleSpecifierPreference.Relative,
                ExcludeLibrarySymbolsInNavTo = Tristate.TSTrue,
                WorkspaceSymbolsScope = WorkspaceSymbolsScope.CurrentProject,
            }
        },
        {
            "stable config overrides unstable",
            """{"unstable": {"quotePreference": "double"}, "preferences": {"quoteStyle": "single"}}""",
            new() { QuotePreference = QuotePreference.Single } // stable wins
        },
        {
            "unstable sets value when no stable config",
            """{"unstable": {"includeAutomaticOptionalChainCompletions": false}}""",
            new() { CompletionPreferences = new() { IncludeAutomaticOptionalChainCompletions = Tristate.TSFalse } }
        },
        {
            "any field can be passed via unstable by its raw name",
            """{"unstable": {"quotePreference": "double", "includeCompletionsForModuleExports": true, "excludeLibrarySymbolsInNavTo": true}}""",
            new()
            {
                QuotePreference = QuotePreference.Double,
                CompletionPreferences = new() { IncludeCompletionsForModuleExports = Tristate.TSTrue },
                ExcludeLibrarySymbolsInNavTo = Tristate.TSTrue,
            }
        },
        {
            "TypeScript raw names work in unstable section",
            """
            {
                "unstable": {
                    "includeCompletionsForModuleExports": true,
                    "quotePreference": "single",
                    "providePrefixAndSuffixTextForRename": true,
                    "includeInlayParameterNameHints": "all",
                    "organizeImportsLocale": "en"
                }
            }
            """,
            new()
            {
                CompletionPreferences = new() { IncludeCompletionsForModuleExports = Tristate.TSTrue },
                QuotePreference = QuotePreference.Single,
                ProvidePrefixAndSuffixTextForRename = Tristate.TSTrue,
                OrganizeImportsLocale = "en",
                InlayHintsPreferences = new() { IncludeInlayParameterNameHints = IncludeInlayParameterNameHints.All },
            }
        },
        {
            "old raw organize imports unicode preferences load as raw state",
            """
            {
                "unstable": {
                    "organizeImportsCollation": "unicode",
                    "organizeImportsCaseFirst": "upper",
                    "organizeImportsIgnoreCase": false,
                    "organizeImportsNumericCollation": true
                }
            }
            """,
            new()
            {
                OrganizeImportsCollation = OrganizeImportsCollation.Unicode,
                OrganizeImportsCaseFirst = OrganizeImportsCaseFirst.Upper,
                OrganizeImportsIgnoreCase = Tristate.TSFalse,
                OrganizeImportsNumericCollation = Tristate.TSTrue,
            }
        },
        {
            "old top-level raw organize imports unicode preferences load as raw state",
            """{"organizeImportsCollation": "unicode", "organizeImportsIgnoreCase": true}""",
            new() { OrganizeImportsCollation = OrganizeImportsCollation.Unicode, OrganizeImportsIgnoreCase = Tristate.TSTrue }
        },
        {
            "new top-level raw organize imports sort is accepted",
            """{"organizeImportsSort": "natural"}""",
            new() { OrganizeImportsSort = OrganizeImportsSort.Natural }
        },
        {
            "old raw organize imports ignore case loads as raw state",
            """{"unstable": {"organizeImportsIgnoreCase": true}}""",
            new() { OrganizeImportsIgnoreCase = Tristate.TSTrue }
        },
        {
            "new raw organize imports sort loads alongside old raw preferences",
            """{"unstable": {"organizeImportsSort": "ordinal", "organizeImportsCollation": "unicode", "organizeImportsIgnoreCase": true}}""",
            new()
            {
                OrganizeImportsSort = OrganizeImportsSort.Ordinal,
                OrganizeImportsCollation = OrganizeImportsCollation.Unicode,
                OrganizeImportsIgnoreCase = Tristate.TSTrue,
            }
        },
        {
            "old nested organize imports unicode preferences load as raw state",
            """
            {
                "preferences": {
                    "organizeImports": {
                        "unicodeCollation": "unicode",
                        "caseSensitivity": "caseSensitive",
                        "numericCollation": true,
                        "caseFirst": "upper"
                    }
                }
            }
            """,
            new()
            {
                OrganizeImportsCollation = OrganizeImportsCollation.Unicode,
                OrganizeImportsIgnoreCase = Tristate.TSFalse,
                OrganizeImportsNumericCollation = Tristate.TSTrue,
                OrganizeImportsCaseFirst = OrganizeImportsCaseFirst.Upper,
            }
        },
        {
            "new nested organize imports sort loads alongside old nested preferences",
            """
            {
                "preferences": {
                    "organizeImports": {
                        "sort": "ordinalIgnoreCase",
                        "unicodeCollation": "unicode",
                        "caseSensitivity": "caseSensitive"
                    }
                }
            }
            """,
            new()
            {
                OrganizeImportsSort = OrganizeImportsSort.OrdinalIgnoreCase,
                OrganizeImportsCollation = OrganizeImportsCollation.Unicode,
                OrganizeImportsIgnoreCase = Tristate.TSFalse,
            }
        },
    };

    [Theory]
    [MemberData(nameof(Unstable))]
    public void ParseUnstable(string name, string config, UserPreferences expected)
    {
        _ = name;
        AssertEqual(expected, new UserPreferences().withConfig(Config(config)));
    }

    private static UserPreferences Parse(string config) => UserPreferences.ParseUserPreferences(Config(config));

    [Fact]
    public void Locale() => Assert.Equal("fr", Parse("""{"typescript": {"locale": "de"}, "js/ts": {"locale": "fr"}}""").Locale);

    [Fact]
    public void ReportStyleChecksAsWarnings()
    {
        Assert.Equal(Tristate.TSFalse, Parse("""{"js/ts": {"reportStyleChecksAsWarnings": false}}""").ReportStyleChecksAsWarnings);
        Assert.Equal(Tristate.TSTrue, UserPreferences.Default.ReportStyleChecksAsWarnings);
        Assert.Equal(Tristate.TSFalse, Parse("""{"js/ts": {"unstable": {"reportStyleChecksAsWarnings": false}}}""").ReportStyleChecksAsWarnings);
    }

    [Theory]
    [InlineData("""{"js/ts": {"validate": {"enabled": false}, "format": {"enabled": false}, "autoClosingTags": {"enabled": false}}}""", false)]
    [InlineData("""{"typescript": {"validate": {"enable": false}, "format": {"enable": false}, "autoClosingTags": false}}""", false)]
    [InlineData(
        """
        {
            "typescript": {"validate": {"enable": false}, "format": {"enable": false}, "autoClosingTags": false},
            "js/ts": {"validate": {"enabled": true}, "format": {"enabled": true}, "autoClosingTags": {"enabled": true}}
        }
        """, true)]
    public void ParseServerFeaturePreferences(string config, bool enabled)
    {
        UserPreferences prefs = Parse(config);
        Tristate expected = CoreUtil.BoolToTristate(enabled);
        Assert.Equal(expected, prefs.ValidateEnabled);
        Assert.Equal(expected, prefs.FormatEnabled);
        Assert.Equal(expected, prefs.AutoClosingTags);
    }

    [Fact]
    public void ParseUserPreferencesEditorFormatting()
    {
        FormatCodeSettings settings = UserPreferences.ParseUserPreferences(new()
        {
            ["editor"] = new Dictionary<string, object?> { ["tabSize"] = 2, ["insertSpaces"] = false },
        }).FormatCodeSettings;
        Assert.Equal(2, settings.TabSize);
        Assert.Equal(2, settings.IndentSize);
        Assert.Equal(Tristate.TSFalse, settings.ConvertTabsToSpaces);
    }

    [Theory]
    [InlineData("""{"js/ts": {"suggest": {"jsdoc": {"enabled": false}}}}""", false, true)]
    [InlineData("""{"typescript": {"suggest": {"completeJSDocs": false}}}""", false, true)]
    [InlineData("""{"typescript": {"suggest": {"completeJSDocs": false}}, "js/ts": {"suggest": {"jsdoc": {"enabled": true}}}}""", true, true)]
    [InlineData("""{"js/ts": {"suggest": {"jsdoc": {"generateReturns": false}}}}""", true, false)]
    [InlineData("""{"typescript": {"suggest": {"jsdoc": {"generateReturns": false}}}}""", true, false)]
    public void ParseJSDocCompletionPreferences(string config, bool complete, bool generateReturns)
    {
        UserPreferences prefs = Parse(config);
        Assert.Equal(CoreUtil.BoolToTristate(complete), prefs.CompleteJSDocs);
        Assert.Equal(CoreUtil.BoolToTristate(generateReturns), prefs.GenerateReturnInDocTemplate);
    }

    [Theory]
    [InlineData("""{"js/ts": {"tsserver": {"automaticTypeAcquisition": {"enabled": false}}}}""", true)]
    [InlineData("""{"typescript": {"disableAutomaticTypeAcquisition": true}}""", true)]
    [InlineData("""{"typescript": {"disableAutomaticTypeAcquisition": true}, "js/ts": {"tsserver": {"automaticTypeAcquisition": {"enabled": true}}}}""", false)]
    [InlineData("{}", false)]
    public void ParseATA(string config, bool disabled) => Assert.Equal(disabled, Parse(config).IsATADisabled());

    // ---- not in the Go tests -------------------------------------------------------------------------------------

    [Fact]
    public void ExcludePatterns()
    {
        Assert.Null(UserPreferences.Default.ParsedAutoImportFileExcludePatterns(CaseSensitivity.CaseSensitive));
        Assert.False(UserPreferences.Default.IsModuleSpecifierExcluded("lodash"));
        UserPreferences preferences = UserPreferences.Default with
        {
            AutoImportFileExcludePatterns = ["/**/node_modules/@types/node"],
            AutoImportSpecifierExcludeRegexes = ["^lod"],
        };
        Assert.True(preferences.ParsedAutoImportFileExcludePatterns(CaseSensitivity.CaseSensitive)!.MatchString("/a/node_modules/@types/node/index.d.ts"));
        Assert.True(preferences.IsModuleSpecifierExcluded("lodash"));
        Assert.Same(preferences.AutoImportSpecifierExcludeRegexes, preferences.ModuleSpecifierPreferences().AutoImportSpecifierExcludeRegexes);
    }

    [Fact]
    public void LSFormatOptions()
    {
        FormatCodeSettings defaults = LsUtilities.GetDefaultFormatCodeSettings();
        FormatCodeSettings settings = LsUtilities.FromLSFormatOptions(defaults, new FormattingOptions { TabSize = 3, InsertSpaces = false });
        Assert.Equal(defaults with { TabSize = 3, IndentSize = 3, ConvertTabsToSpaces = Tristate.TSFalse }, settings);
        settings = LsUtilities.FromLSFormatOptions(settings, new FormattingOptions { TabSize = 2, InsertSpaces = true, TrimTrailingWhitespace = false });
        Assert.Equal(defaults with { TabSize = 2, IndentSize = 2, TrimTrailingWhitespace = Tristate.TSFalse }, settings);

        FormattingOptions options = settings.ToLSFormatOptions();
        Assert.Equal(2u, options.TabSize);
        Assert.True(options.InsertSpaces);
        Assert.Equal(false, options.TrimTrailingWhitespace);
    }
}
