using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TsSharp.Fourslash.Comparison;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Semver;
using TsSharp.TestUtil.ContentMapperTest;
using StringUtil = TsSharp.Core.StringUtil;

namespace TsSharp.Fourslash;

/// <summary>Go language constructs and builtin functions that the translated tests use.</summary>
internal static class Go
{
    /// <summary><c>for i, item := range items</c></summary>
    internal static IEnumerable<(int, TItem)> Enumerate<TItem>(IReadOnlyList<TItem> items)
    {
        for (int i = 0; i < items.Count; i++) yield return (i, items[i]);
    }

    /// <summary>Go: <c>core.Filter</c>.</summary>
    internal static TItem[] Filter<TItem>(IReadOnlyList<TItem>? items, Func<TItem, bool> keep)
    {
        var result = new List<TItem>();
        foreach (TItem item in items ?? [])
        {
            if (keep(item)) result.Add(item);
        }
        return [.. result];
    }

    /// <summary>Go: <c>slices.Concat</c>.</summary>
    internal static TItem[] Concat<TItem>(params TItem[]?[] lists)
    {
        var result = new List<TItem>();
        foreach (TItem[]? list in lists) result.AddRange(list ?? []);
        return [.. result];
    }

    /// <summary>Go: <c>stringtestutil.Dedent</c>.</summary>
    internal static string Dedent(string text)
    {
        string[] lines = text.Split('\n');
        // Remove blank lines in the beginning and end and convert all tabs in the beginning of line to spaces
        int startLine = -1;
        int lastLine = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.TrimStart();
            if (trimmed != "") lines[i] = line[..^trimmed.Length].Replace("\t", "    ") + trimmed;
            else continue;
            if (startLine == -1) startLine = i;
            lastLine = i;
        }
        lines = lines[startLine..(lastLine + 1)];
        int indentation = StringUtil.GuessIndentation(Array.ConvertAll(lines, static line => line.Trim() == "" ? "" : line));
        for (int i = 0; i < lines.Length && indentation > 0; i++)
        {
            lines[i] = lines[i].Length > indentation ? lines[i][indentation..] : "";
        }
        return string.Join('\n', lines);
    }

    /// <summary>Go: <c>string(quotePreference)</c>.</summary>
    internal static string String(QuotePreference preference) => preference switch
    {
        QuotePreference.Double => "double",
        QuotePreference.Single => "single",
        QuotePreference.Auto => "auto",
        _ => "",
    };
}

/// <summary>Go: <c>defer action()</c>, as a <c>using</c> declaration.</summary>
internal sealed class Deferred(Action action) : IDisposable
{
    public void Dispose() => action();
}

/// <summary>Go: <c>fmt</c>, for the verbs that the tests use.</summary>
internal static class Fmt
{
    internal static string Sprintf(string format, params object?[] args)
    {
        var result = new StringBuilder();
        int next = 0;
        for (int i = 0; i < format.Length; i++)
        {
            if (format[i] != '%')
            {
                result.Append(format[i]);
                continue;
            }
            char verb = format[++i];
            if (verb == '%')
            {
                result.Append('%');
                continue;
            }
            object? arg = args[next++];
            result.Append(verb switch
            {
                'q' => Strconv.Quote((string)arg!),
                's' or 'd' or 't' or 'v' => Convert.ToString(arg is bool b ? (b ? "true" : "false") : arg, CultureInfo.InvariantCulture),
                _ => throw new FormatException($"Sprintf: unknown verb %{verb}"),
            });
        }
        return next == args.Length ? result.ToString() : throw new FormatException("Sprintf: extra arguments");
    }
}

/// <summary>Go: <c>strconv</c>.</summary>
internal static class Strconv
{
    internal static string Quote(string s) => SemverUtil.GoQuote(s);
}

/// <summary>Go: <c>strings</c>.</summary>
internal static class Strings
{
    internal static bool HasPrefix(string s, string prefix) => s.StartsWith(prefix, StringComparison.Ordinal);

    internal static bool HasSuffix(string s, string suffix) => s.EndsWith(suffix, StringComparison.Ordinal);

    internal static int Index(string s, string substring) => s.IndexOf(substring, StringComparison.Ordinal);

    internal static string Join(IEnumerable<string> items, string separator) => string.Join(separator, items);

    internal static string ReplaceAll(string s, string old, string @new) => s.Replace(old, @new, StringComparison.Ordinal);

    internal static Replacer NewReplacer(params string[] oldNew) => new(oldNew);

    /// <summary>At each position the first matching pair is replaced; what was inserted is not looked at again.</summary>
    internal sealed class Replacer(string[] oldNew)
    {
        internal string Replace(string s)
        {
            var result = new StringBuilder();
            for (int i = 0; i < s.Length;)
            {
                int pair = 0;
                while (pair < oldNew.Length && string.CompareOrdinal(s, i, oldNew[pair], 0, oldNew[pair].Length) != 0) pair += 2;
                if (pair < oldNew.Length)
                {
                    result.Append(oldNew[pair + 1]);
                    i += oldNew[pair].Length;
                }
                else
                {
                    result.Append(s[i++]);
                }
            }
            return result.ToString();
        }
    }

    internal sealed class Builder
    {
        private readonly StringBuilder _builder = new();

        internal void WriteString(string s) => _builder.Append(s);

        internal string String() => _builder.ToString();
    }
}

/// <summary>Go: <c>gotest.tools/v3/assert</c>.</summary>
internal static class Assert
{
    /// <summary>Go: <c>assert.Assert</c>.</summary>
    internal static void True(T t, bool condition, string message = "assertion failed")
    {
        if (!condition) t.Fatal(message);
    }

    internal static void Equal<TValue>(T t, TValue actual, TValue expected, string message = "")
    {
        if (EqualityComparer<TValue>.Default.Equals(actual, expected)) return;
        t.Fatal($"{message}\n{Diff.Compare(actual, expected)}");
    }

    internal static void DeepEqual(T t, object? actual, object? expected)
    {
        string diff = Diff.Compare(actual, expected);
        if (diff != "") t.Fatal(diff);
    }
}

/// <summary>Go: the functions of <c>ls</c> that build the expected sort texts of completions.</summary>
internal static class Ls
{
    /// <summary>Go: <c>ls.SortTextLocationPriority</c>.</summary>
    internal const string SortTextLocationPriority = "11";

    /// <summary>Go: <c>ls.SortTextAutoImportSuggestions</c>.</summary>
    internal const string SortTextAutoImportSuggestions = "16";

    internal static string DeprecateSortText(string original) => "z" + original;

    internal static string SortBelow(string original) => original + "1";

    internal static string ObjectLiteralPropertySortText(string presetSortText, string symbolDisplayName) =>
        presetSortText + "\0" + symbolDisplayName + "\0";
}

/// <summary>Go: package <c>contentmappertest</c>, which is a namespace here.</summary>
internal static class ContentMapperTest
{
    internal static string PackageJSON(string mapper) => ContentMapperTestUtil.PackageJSON(mapper);

    internal static ContentMapping.Spawner NewSpawner() => ContentMapperTestUtil.NewSpawner();
}
