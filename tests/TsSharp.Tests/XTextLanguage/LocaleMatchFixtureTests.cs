// Checks the golang.org/x/text/language port (TsSharp.XTextLanguage) against tests/fixtures/localematch/matches.tsv,
// which tools/xtextlang/localematch (scripts/gen_xtext_language.py) produced with the Go library: for each input,
// language.Parse's tag and ok, and the index and confidence that tsgo's localized-diagnostics matcher returns.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using TsSharp.DiagnosticMessages;
using TsSharp.Localization;
using TsSharp.XTextLanguage;
using Xunit;

namespace TsSharp.Tests;

public class LocaleMatchFixtureTests
{
    internal sealed record Case(string Input, string Parsed, bool Ok, int Index, Confidence Confidence, int Line);

    internal static List<Case> LoadCases()
    {
        string path = Path.Combine(TsSharp.Baselines.Infrastructure.ReferenceLocator.FindRepoRoot(), "tests", "fixtures", "localematch", "matches.tsv");
        var cases = new List<Case>();
        string[] lines = File.ReadAllText(path, Encoding.UTF8).Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }
            string[] f = line.Split('\t');
            Assert.True(f.Length == 5, $"line {i + 1}: expected 5 fields");
            cases.Add(new Case(GoUnquote(f[0]), f[1], bool.Parse(f[2]), int.Parse(f[3], CultureInfo.InvariantCulture),
                Enum.Parse<Confidence>(f[4]), i + 1));
        }
        return cases;
    }

    [Fact]
    public void FixtureIsLarge()
    {
        Assert.True(LoadCases().Count > 2500);
    }

    [Fact]
    public void ParseMatchesGo()
    {
        var failures = new List<string>();
        foreach (Case c in LoadCases())
        {
            (LanguageTag tag, Exception? err) = LanguagePkg.Parse(c.Input);
            string parsed = tag.ToString();
            if (parsed != c.Parsed || (err is null) != c.Ok)
            {
                failures.Add($"line {c.Line} {Quote(c.Input)}: got {parsed} ok={err is null}, want {c.Parsed} ok={c.Ok}");
            }
        }
        Assert.True(failures.Count == 0, failures.Count + " mismatches:\n" + string.Join("\n", failures.GetRange(0, Math.Min(40, failures.Count))));
    }

    [Fact]
    public void MatchMatchesGo()
    {
        var failures = new List<string>();
        Matcher matcher = DiagnosticsUtil.LocaleTagMatcher;
        foreach (Case c in LoadCases())
        {
            (LanguageTag tag, _) = LanguagePkg.Parse(c.Input);
            (int index, Confidence confidence) = matcher.Match(tag);
            if (index != c.Index || confidence != c.Confidence)
            {
                failures.Add($"line {c.Line} {Quote(c.Input)} ({tag}): got {index} {confidence}, want {c.Index} {c.Confidence}");
            }
        }
        Assert.True(failures.Count == 0, failures.Count + " mismatches:\n" + string.Join("\n", failures.GetRange(0, Math.Min(40, failures.Count))));
    }

    // What tsgo does with the match: the table of the matched tag when the confidence is at least Low, else English.
    [Fact]
    public void LocaleUtilParseAndTableSelectionMatchGo()
    {
        foreach (Case c in LoadCases())
        {
            (Locale locale, bool ok) = LocaleUtil.Parse(c.Input);
            Assert.Equal(c.Ok, ok);
            Assert.Equal(c.Parsed == "und" ? "" : c.Parsed, locale.ToString());
            bool expectTable = c.Confidence >= Confidence.Low && c.Index > 0 && c.Parsed != "und";
            IReadOnlyDictionary<string, string>? table = DiagnosticsUtil.GetLocalizedMessages(locale);
            Assert.True(expectTable == (table is not null), $"line {c.Line} {Quote(c.Input)}: table expected {expectTable}");
            if (table is not null)
            {
                string tableTag = DiagnosticsUtil.LocaleTags[c.Index];
                Assert.Same(DiagnosticsUtil.GetLocalizedMessages(LocaleUtil.Parse(tableTag).locale), table);
            }
        }
    }

    private static string Quote(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (char ch in s)
        {
            if (ch < ' ' || ch == '"' || ch == '\\')
            {
                sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
            }
            else
            {
                sb.Append(ch);
            }
        }
        return sb.Append('"').ToString();
    }

    // strconv.Unquote for the output of Go's %q.
    internal static string GoUnquote(string quoted)
    {
        Assert.True(quoted.Length >= 2 && quoted[0] == '"' && quoted[^1] == '"', "not a Go string literal: " + quoted);
        string body = quoted[1..^1];
        var bytes = new List<byte>();
        for (int i = 0; i < body.Length; i++)
        {
            char c = body[i];
            if (c != '\\')
            {
                int len = char.IsSurrogatePair(body, i) ? 2 : 1;
                bytes.AddRange(Encoding.UTF8.GetBytes(body.Substring(i, len)));
                i += len - 1;
                continue;
            }
            char e = body[++i];
            switch (e)
            {
                case 'a': bytes.Add(7); break;
                case 'b': bytes.Add(8); break;
                case 'f': bytes.Add(12); break;
                case 'n': bytes.Add(10); break;
                case 'r': bytes.Add(13); break;
                case 't': bytes.Add(9); break;
                case 'v': bytes.Add(11); break;
                case '\\': bytes.Add((byte)'\\'); break;
                case '"': bytes.Add((byte)'"'); break;
                case 'x': bytes.Add(Convert.ToByte(body.Substring(i + 1, 2), 16)); i += 2; break;
                case 'u': bytes.AddRange(Encoding.UTF8.GetBytes(char.ConvertFromUtf32(Convert.ToInt32(body.Substring(i + 1, 4), 16)))); i += 4; break;
                case 'U': bytes.AddRange(Encoding.UTF8.GetBytes(char.ConvertFromUtf32(Convert.ToInt32(body.Substring(i + 1, 8), 16)))); i += 8; break;
                default: throw new InvalidOperationException("unexpected Go escape \\" + e);
            }
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}
