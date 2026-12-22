// Ported from TypeScript v7.1.2: tsc/internal/diagnostics/diagnostics_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TsSharp.DiagnosticMessages;
using Xunit;
using static TsSharp.DiagnosticMessages.Diagnostics;
using Diags = TsSharp.DiagnosticMessages.Diagnostics;
using Loc = TsSharp.Localization.Locale;

namespace TsSharp.Tests;

internal static class ReferencePaths
{
    private const string AbsoluteFallback = "F:/ru/myprojects/dec/ts-sharp/external/TypeScript";

    /// <summary>The TypeScript reference checkout (external/TypeScript), or null when it is not available.</summary>
    public static string? TypeScriptRoot()
    {
        for (string? dir = AppContext.BaseDirectory; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            string candidate = Path.Combine(dir, "external", "TypeScript");
            if (Directory.Exists(Path.Combine(candidate, "tsc", "internal"))) return candidate;
        }
        return Directory.Exists(AbsoluteFallback) ? AbsoluteFallback : null;
    }

    public static string DiagnosticsFile(string name)
    {
        string? root = TypeScriptRoot();
        string? path = root is null ? null : Path.Combine(root, "tsc", "internal", "diagnostics", name);
        if (path is null || !File.Exists(path))
        {
            Assert.Skip($"reference file tsc/internal/diagnostics/{name} not found (external/TypeScript checkout missing)");
        }
        return path;
    }
}

public class DiagnosticsLocalizeTests
{
    private static Loc Parse(string s)
    {
        (Loc locale, bool ok) = TsSharp.Localization.LocaleUtil.Parse(s);
        Assert.True(ok, s);
        return locale;
    }

    public static TheoryData<string, Message, string, string[], string> EnglishCases() => new()
    {
        { "english default", Identifier_expected, "en", [], "Identifier expected." },
        { "undefined locale uses english", Identifier_expected, "und", [], "Identifier expected." },
        { "with single argument", X_0_expected, "en", [")"], "')' expected." },
        { "with multiple arguments", The_parser_expected_to_find_a_1_to_match_the_0_token_here, "en", ["{", "}"], "The parser expected to find a '}' to match the '{' token here." },
        { "fallback to english for unknown locale", Identifier_expected, "af-ZA", [], "Identifier expected." },
    };

    [Theory]
    [MemberData(nameof(EnglishCases))]
    public void TestLocalize(string name, Message message, string locale, string[] args, string expected)
    {
        _ = name;
        object?[] boxed = args;
        Assert.Equal(expected, message.Localize(Parse(locale), boxed));
    }

    // The localized cases of Go's TestLocalize.
    public static TheoryData<string, Message, string, string[], string> LocalizedCases() => new()
    {
        { "german", Identifier_expected, "de-DE", [], "Es wurde ein Bezeichner erwartet." },
        { "french", Identifier_expected, "fr-FR", [], "Identificateur attendu." },
        { "spanish", Identifier_expected, "es-ES", [], "Se esperaba un identificador." },
        { "japanese", Identifier_expected, "ja-JP", [], "識別子が必要です。" },
        { "chinese simplified", Identifier_expected, "zh-CN", [], "应为标识符。" },
        { "korean", Identifier_expected, "ko-KR", [], "식별자가 필요합니다." },
        { "russian", Identifier_expected, "ru-RU", [], "Ожидался идентификатор." },
        { "german with args", X_0_expected, "de-DE", [")"], "\")\" wurde erwartet." },
    };

    [Theory]
    [MemberData(nameof(LocalizedCases))]
    public void TestLocalize_Localized(string name, Message message, string locale, string[] args, string expected)
    {
        _ = name;
        object?[] boxed = args;
        Assert.Equal(expected, message.Localize(Parse(locale), boxed));
    }

    // Matcher fallbacks that reach the tables: bare languages, other regions, scripts, 3-letter codes.
    [Theory]
    [InlineData("cs", "Verze 1")]
    [InlineData("CS_cz", "Verze 1")]
    [InlineData("ces", "Verze 1")]
    [InlineData("de-CH", "Version 1")]
    [InlineData("zh", "版本 1")]
    [InlineData("zh-Hant", "版本 1")]
    [InlineData("zh-HK", "版本 1")]
    [InlineData("pt", "Versão 1")]
    [InlineData("pt-PT", "Versão 1")]
    [InlineData("es-MX", "Versión 1")]
    [InlineData("en-GB", "Version 1")]
    [InlineData("sk", "Version 1")]
    public void Localize_MatchedLocales(string locale, string expected)
    {
        (Loc loc, _) = TsSharp.Localization.LocaleUtil.Parse(locale);
        Assert.Equal(expected, Version_0.Localize(loc, "1"));
    }

    [Fact]
    public void Localize_TraditionalAndSimplifiedChineseDiffer()
    {
        // zh-TW and zh-CN share "版本 {0}" but not every message; zh-HK must use the Traditional table.
        Assert.Same(DiagnosticsUtil.GetLocalizedMessages(Parse("zh-TW")), DiagnosticsUtil.GetLocalizedMessages(Parse("zh-HK")));
        Assert.NotSame(DiagnosticsUtil.GetLocalizedMessages(Parse("zh-TW")), DiagnosticsUtil.GetLocalizedMessages(Parse("zh-CN")));
        Assert.Null(DiagnosticsUtil.GetLocalizedMessages(Parse("en")));
        Assert.Null(DiagnosticsUtil.GetLocalizedMessages(Loc.Default));
    }

    [Theory]
    [InlineData("Identifier_expected_1003", new string[0], "Identifier expected.")]
    [InlineData("_0_expected_1005", new[] { ")" }, "')' expected.")]
    public void TestLocalize_ByKey(string key, string[] args, string expected)
    {
        Assert.Equal(expected, DiagnosticsUtil.Localize(Parse("en"), null, key, args));
    }

    [Fact]
    public void Localize_UnknownKeyThrows()
    {
        var e = Assert.Throws<InvalidOperationException>(() => DiagnosticsUtil.Localize(Loc.Default, null, "Removed_diagnostic_99999"));
        Assert.Equal("Unknown diagnostic message: Removed_diagnostic_99999", e.Message);
    }

    [Fact]
    public void Localize_DefaultLocaleAndObjectArgs()
    {
        Assert.Equal("Type 'number' is not assignable to type 'string'.",
            Type_0_is_not_assignable_to_type_1.Localize(Loc.Default, "number", "string"));
        Assert.Equal("Expected 1 arguments, but got 2.", Expected_0_arguments_but_got_1.Localize(Loc.Default, 1, 2));
    }

    // Go: validateLocalizedMessages over loc/*.generated.json — every translation of a known key must use
    // exactly the placeholders of the English text. With English-only tables this checks our keys and texts
    // against the real handback files.
    [Fact]
    public void LocaleHandbackFilesUsePlaceholdersOfEnglishText()
    {
        string anyFile = ReferencePaths.DiagnosticsFile("diagnosticMessages.json");
        string locDir = Path.Combine(Path.GetDirectoryName(anyFile)!, "loc");
        if (!Directory.Exists(locDir)) Assert.Skip("loc directory not found");
        string[] files = Directory.GetFiles(locDir, "*.generated.json");
        Assert.NotEmpty(files);
        int checkedCount = 0;
        foreach (string file in files)
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(file));
            foreach (JsonProperty p in doc.RootElement.EnumerateObject())
            {
                Message? message = DiagnosticsUtil.KeyToMessage(p.Name);
                if (message is null) continue;
                HashSet<string> localized = PlaceholderSet(p.Value.GetString()!);
                HashSet<string> english = PlaceholderSet(message.ToString());
                Assert.True(localized.SetEquals(english), $"placeholder mismatch for \"{p.Name}\" in {Path.GetFileName(file)}");
                checkedCount++;
            }
        }
        Assert.True(checkedCount > 1000, $"only {checkedCount} localized messages matched known keys");
    }

    /// <summary>Go: <c>validateLocaleFile</c>.</summary>
    private static void ValidateLocaleFile(string data, IReadOnlyDictionary<string, string>? runtimeMessages)
    {
        Assert.Null(TsSharp.Json.JsonUtil.Unmarshal(data, out object? parsed));
        var handback = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, object?> entry in (IDictionary<string, object?>)parsed!)
        {
            handback[entry.Key] = (string)entry.Value!;
        }
        // validateLocalizedMessages
        foreach (KeyValuePair<string, string> entry in handback)
        {
            Message? message = DiagnosticsUtil.KeyToMessage(entry.Key);
            if (message is null) continue;
            HashSet<string> localized = PlaceholderSet(entry.Value);
            HashSet<string> english = PlaceholderSet(message.ToString());
            Assert.True(localized.Count == english.Count, $"placeholder mismatch for \"{entry.Key}\"");
            foreach (string placeholder in english)
            {
                Assert.True(localized.Contains(placeholder), $"localized diagnostic \"{entry.Key}\" is missing placeholder {placeholder}");
            }
        }

        var orderedMessages = new TsSharp.Collections.OrderedMap<string, string>();
        var activeMessages = new Dictionary<string, string>(StringComparer.Ordinal);
        var keys = new List<string>(handback.Keys);
        keys.Sort(TsSharp.Core.StringUtil.CompareCodePoints);
        foreach (string key in keys)
        {
            orderedMessages.Set(key, handback[key]);
            if (DiagnosticsUtil.KeyToMessage(key) is not null)
            {
                activeMessages[key] = handback[key];
            }
        }
        (string expected, Exception? err) = TsSharp.Json.JsonUtil.MarshalIndent(orderedMessages, "", "  ");
        Assert.Null(err);
        expected += "\n";
        Assert.True(data == expected, "handback must use sorted keys and canonical formatting");

        if (activeMessages.Count == 0)
        {
            Assert.Equal(0, runtimeMessages?.Count ?? 0);
        }
        else
        {
            Assert.NotNull(runtimeMessages);
            Assert.Equal(activeMessages.Count, runtimeMessages.Count);
            foreach (KeyValuePair<string, string> entry in activeMessages)
            {
                Assert.True(runtimeMessages.TryGetValue(entry.Key, out string? runtime), "runtime table lacks " + entry.Key);
                Assert.Equal(entry.Value, runtime);
            }
        }
    }

    /// <summary>Go: TestLocaleFiles — each handback is canonical and its active messages are exactly the embedded runtime table.</summary>
    [Fact]
    public void TestLocaleFiles()
    {
        string anyFile = ReferencePaths.DiagnosticsFile("diagnosticMessages.json");
        string locDir = Path.Combine(Path.GetDirectoryName(anyFile)!, "loc");
        if (!Directory.Exists(locDir)) Assert.Skip("loc directory not found");
        string[] files = Directory.GetFiles(locDir, "*.generated.json");
        Assert.NotEmpty(files);
        Assert.Equal(DiagnosticsUtil.LocaleTags.Length - 1, files.Length);
        foreach (string path in files)
        {
            string localeName = Path.GetFileName(path)[..^".generated.json".Length];
            ValidateLocaleFile(File.ReadAllText(path), DiagnosticsUtil.GetLocalizedMessages(Parse(localeName)));
        }
    }

    [Fact]
    public void TestLocaleFilesIgnoreStaleDiagnostics()
    {
        string data = "{\n" +
            "  \"Identifier_expected_1003\": \"Known translation.\",\n" +
            "  \"Removed_diagnostic_99999\": \"Stale translation.\"\n" +
            "}\n";
        ValidateLocaleFile(data, new Dictionary<string, string> { ["Identifier_expected_1003"] = "Known translation." });
        ValidateLocaleFile("{\n  \"Removed_diagnostic_99999\": \"Stale translation.\"\n}\n", null);
    }

    // loc_generated.go is hand-ported: its matcher tags, their order and the embedded file names must match Go's.
    [Fact]
    public void LocGeneratedMatchesGo()
    {
        string go = File.ReadAllText(ReferencePaths.DiagnosticsFile("loc_generated.go"));
        var tags = new List<string> { "en" };
        Assert.Contains("\tlanguage.English,\n", go, StringComparison.Ordinal);
        foreach (Match m in Regex.Matches(go, "^\\tlanguage\\.MustParse\\(\"([^\"]+)\"\\),$", RegexOptions.Multiline))
        {
            tags.Add(m.Groups[1].Value);
        }
        Assert.Equal(tags, DiagnosticsUtil.LocaleTags);
        var embeds = new List<string>();
        foreach (Match m in Regex.Matches(go, "^//go:embed loc/(\\S+)\\.json\\.gz$", RegexOptions.Multiline))
        {
            embeds.Add(m.Groups[1].Value);
        }
        Assert.Equal(tags.GetRange(1, tags.Count - 1), embeds);
        foreach (string tag in embeds)
        {
            Assert.NotNull(typeof(Message).Assembly.GetManifestResourceInfo("loc/" + tag + ".json.gz"));
            // The embedded copy is byte-identical to the reference (scripts/sync_locale_tables.py).
            string reference = Path.Combine(Path.GetDirectoryName(ReferencePaths.DiagnosticsFile("loc_generated.go"))!, "loc", tag + ".json.gz");
            using Stream embedded = typeof(Message).Assembly.GetManifestResourceStream("loc/" + tag + ".json.gz")!;
            using var copy = new MemoryStream();
            embedded.CopyTo(copy);
            Assert.True(copy.ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(reference)), tag + ".json.gz differs from the reference");
        }
    }

    private static HashSet<string> PlaceholderSet(string text)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(text, @"\{[0-9]+\}")) result.Add(m.Value);
        return result;
    }
}

public class DiagnosticsMessageTests
{
    [Fact]
    public void MessageAccessors()
    {
        Message m = X_0_expected;
        Assert.Equal(1005, m.Code());
        Assert.Equal(Category.Error, m.Category());
        Assert.Equal("_0_expected_1005", m.Key());
        Assert.Equal("'{0}' expected.", m.ToString());
        Assert.False(m.ReportsUnnecessary());
        Assert.False(m.ElidedInCompatibilityPyramid());
        Assert.False(m.ReportsDeprecated());
    }

    [Fact]
    public void NewAdHocMessage()
    {
        Message m = DiagnosticsUtil.NewAdHocMessage("hello {0}");
        Assert.Equal(-1, m.Code());
        Assert.Equal(Category.Error, m.Category());
        Assert.Equal("-1", m.Key());
        Assert.Equal("hello {0}", m.ToString());
        Assert.Equal("hello world", m.Localize(Loc.Default, "world"));
    }

    [Fact]
    public void CategoryNameAndString()
    {
        Assert.Equal("warning", Category.Warning.Name());
        Assert.Equal("error", Category.Error.Name());
        Assert.Equal("suggestion", Category.Suggestion.Name());
        Assert.Equal("message", Category.Message.Name());
        Assert.Throws<InvalidOperationException>(() => ((Category)7).Name());

        Assert.Equal("CategoryWarning", Category.Warning.String());
        Assert.Equal("CategoryError", Category.Error.String());
        Assert.Equal("CategorySuggestion", Category.Suggestion.String());
        Assert.Equal("CategoryMessage", Category.Message.String());
        Assert.Equal("Category(7)", ((Category)7).String());
        Assert.Equal("Category(-1)", ((Category)(-1)).String());
        Assert.Equal(0, (int)Category.Warning);
        Assert.Equal(3, (int)Category.Message);
    }

    [Fact]
    public void FlagsArePropagated()
    {
        Assert.True(Call_signature_return_types_0_and_1_are_incompatible.ElidedInCompatibilityPyramid());
        int unnecessary = 0, deprecated = 0, elided = 0;
        foreach (Message m in Diags.CreateAllMessages())
        {
            if (m.ReportsUnnecessary()) unnecessary++;
            if (m.ReportsDeprecated()) deprecated++;
            if (m.ElidedInCompatibilityPyramid()) elided++;
        }
        Assert.Equal((9, 2, 4), (unnecessary, deprecated, elided));
    }

    [Fact]
    public void KeyLookupReturnsTheGeneratedInstances()
    {
        Message[] all = Diags.CreateAllMessages();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        int previousCode = int.MinValue;
        foreach (Message m in all)
        {
            Assert.True(keys.Add(m.Key()), "duplicate key " + m.Key());
            Assert.Same(m, DiagnosticsUtil.KeyToMessage(m.Key()));
            Assert.True(m.Code() > previousCode, "allMessages must be sorted by code");
            previousCode = m.Code();
        }
        Assert.Null(DiagnosticsUtil.KeyToMessage("Removed_diagnostic_99999"));
    }

    [Fact]
    public void MessageCountMatchesDiagnosticMessagesJson()
    {
        string path = ReferencePaths.DiagnosticsFile("diagnosticMessages.json");
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(path));
        int count = 0;
        foreach (JsonProperty _ in doc.RootElement.EnumerateObject()) count++;
        Assert.Equal(count, Diags.CreateAllMessages().Length);
    }

    private static readonly Regex GoMessageLine = new(
        "^var (\\w+) = &Message\\{code: (-?\\d+), category: Category(\\w+), key: \"((?:[^\"\\\\]|\\\\.)*)\", text: \"((?:[^\"\\\\]|\\\\.)*)\"" +
        "(, reportsUnnecessary: true)?(, elidedInCompatibilityPyramid: true)?(, reportsDeprecated: true)?\\}\\r?$",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex GoAllMessagesEntry = new("^\\t&(\\w+),\\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    [Fact]
    public void EveryGoIdentifierExistsWithSameCodeKeyTextAndFlags()
    {
        string go = File.ReadAllText(ReferencePaths.DiagnosticsFile("diagnostics_generated.go"));
        MatchCollection matches = GoMessageLine.Matches(go);
        Assert.True(matches.Count > 2000, $"parsed only {matches.Count} Go messages");

        Message[] all = Diags.CreateAllMessages();
        Assert.Equal(matches.Count, all.Length);
        int i = 0;
        foreach (Match m in matches)
        {
            string name = m.Groups[1].Value;
            FieldInfo? field = typeof(Diags).GetField(name, BindingFlags.Public | BindingFlags.Static);
            Assert.True(field is not null, "missing C# diagnostic " + name);
            var message = (Message)field.GetValue(null)!;
            Assert.Equal(int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture), message.Code());
            Assert.Equal(Enum.Parse<Category>(m.Groups[3].Value), message.Category());
            Assert.Equal(GoUnquote(m.Groups[4].Value), message.Key());
            Assert.Equal(GoUnquote(m.Groups[5].Value), message.ToString());
            Assert.Equal(m.Groups[6].Success, message.ReportsUnnecessary());
            Assert.Equal(m.Groups[7].Success, message.ElidedInCompatibilityPyramid());
            Assert.Equal(m.Groups[8].Success, message.ReportsDeprecated());
            // Same order as the Go declarations.
            Assert.Same(message, all[i++]);
        }

        // allMessages order.
        int allStart = go.IndexOf("var allMessages", StringComparison.Ordinal);
        Assert.True(allStart > 0);
        MatchCollection entries = GoAllMessagesEntry.Matches(go, allStart);
        Assert.Equal(all.Length, entries.Count);
        for (int k = 0; k < entries.Count; k++)
        {
            Assert.Same(typeof(Diags).GetField(entries[k].Groups[1].Value)!.GetValue(null), all[k]);
        }
    }

    // Minimal strconv.Unquote for the escapes Go's %q emits for these (ASCII) texts.
    private static string GoUnquote(string body)
    {
        var sb = new StringBuilder(body.Length);
        for (int i = 0; i < body.Length; i++)
        {
            char c = body[i];
            if (c != '\\')
            {
                sb.Append(c);
                continue;
            }
            char e = body[++i];
            switch (e)
            {
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case 'r': sb.Append('\r'); break;
                case '\\': sb.Append('\\'); break;
                case '"': sb.Append('"'); break;
                case 'u': sb.Append((char)Convert.ToInt32(body.Substring(i + 1, 4), 16)); i += 4; break;
                case 'x': sb.Append((char)Convert.ToInt32(body.Substring(i + 1, 2), 16)); i += 2; break;
                default: throw new InvalidOperationException("unexpected Go escape \\" + e);
            }
        }
        return sb.ToString();
    }
}
