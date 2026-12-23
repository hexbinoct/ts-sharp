using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using TsSharp.Baselines.TsBaseline;

namespace TsSharp.Fourslash.Comparison;

/// <summary>
/// Structural comparison of LSP objects (Go: <c>cmp.Diff</c>). As in Go, null and an empty array are different. The
/// result is empty when the values are equal, otherwise one line per difference with its path; Go prints a different
/// format, which no baseline contains.
/// </summary>
internal static class Diff
{
    private const int MaxDifferences = 20;

    private static readonly ConcurrentDictionary<Type, FieldInfo[]> s_fields = new();

    /// <param name="actual">The first value.</param>
    /// <param name="expected">The second value.</param>
    /// <param name="ignored">Fields that are not compared, wherever they occur (Go: <c>ignorePaths</c>).</param>
    internal static string Compare(object? actual, object? expected, params string[] ignored)
    {
        var result = new StringBuilder();
        int count = 0;
        compare("", actual, expected, ignored, result, ref count);
        return result.ToString();
    }

    private static void compare(string path, object? actual, object? expected, string[] ignored, StringBuilder result, ref int count)
    {
        if (count >= MaxDifferences) return;
        actual = unwrap(actual);
        expected = unwrap(expected);
        if (ReferenceEquals(actual, expected)) return;
        if (actual is null || expected is null || actual.GetType() != expected.GetType())
        {
            report(path, Show(actual), Show(expected), result, ref count);
            return;
        }
        switch (actual)
        {
            case string text:
                if (text != (string)expected) report(path, text, (string)expected, result, ref count);
                return;
            case IDictionary actualMap:
                var expectedMap = (IDictionary)expected;
                foreach (DictionaryEntry entry in actualMap)
                {
                    if (expectedMap.Contains(entry.Key)) compare($"{path}[{entry.Key}]", entry.Value, expectedMap[entry.Key], ignored, result, ref count);
                    else report($"{path}[{entry.Key}]", Show(entry.Value), "(missing)", result, ref count);
                }
                foreach (object key in expectedMap.Keys)
                {
                    if (!actualMap.Contains(key)) report($"{path}[{key}]", "(missing)", Show(expectedMap[key]), result, ref count);
                }
                return;
            case IList actualList:
                var expectedList = (IList)expected;
                if (actualList.Count != expectedList.Count)
                {
                    report(path, Show(actual), Show(expected), result, ref count);
                    return;
                }
                for (int i = 0; i < actualList.Count; i++) compare($"{path}[{i}]", actualList[i], expectedList[i], ignored, result, ref count);
                return;
        }
        if (actual.GetType().IsValueType)
        {
            if (!actual.Equals(expected)) report(path, Show(actual), Show(expected), result, ref count);
            return;
        }
        foreach (FieldInfo field in fieldsOf(actual.GetType()))
        {
            if (Array.IndexOf(ignored, field.Name) < 0)
            {
                compare(path + "." + field.Name, field.GetValue(actual), field.GetValue(expected), ignored, result, ref count);
            }
        }
    }

    private static object? unwrap(object? value) => value is IUnion union ? union.Value : value;

    private static FieldInfo[] fieldsOf(Type type)
    {
        if (type.Namespace == "TsSharp.Lsp.LsProto") return s_fields.GetOrAdd(type, static t => t.GetFields(BindingFlags.Public | BindingFlags.Instance));
        throw new InvalidOperationException($"Diff does not know how to compare {type}");
    }

    private static void report(string path, string actual, string expected, StringBuilder result, ref int count)
    {
        count++;
        result.Append(path == "" ? "value" : path).Append(":\n");
        if (actual.Contains('\n') || expected.Contains('\n'))
        {
            result.Append(Text("actual", "expected", actual, expected)).Append('\n');
        }
        else
        {
            result.Append("  actual:   ").Append(actual).Append("\n  expected: ").Append(expected).Append('\n');
        }
    }

    /// <summary>Go: <c>baseline.DiffText</c>.</summary>
    internal static string Text(string oldName, string newName, string oldText, string newText) =>
        Patience.UnifiedDiffTextWithOptions(Patience.Diff(oldText.Split('\n'), newText.Split('\n')), 3, 3, oldName, newName);

    /// <summary>A short description for messages.</summary>
    internal static string Show(object? value) => show(unwrap(value), depth: 0);

    private static string show(object? value, int depth)
    {
        switch (unwrap(value))
        {
            case null: return "null";
            case string text: return depth == 0 ? text : Strconv.Quote(text);
            case bool b: return b ? "true" : "false";
            case IList list:
                var items = new List<string>();
                for (int i = 0; i < list.Count && i < 20; i++) items.Add(show(list[i], depth + 1));
                return $"[{list.Count}: {string.Join(", ", items)}{(list.Count > 20 ? ", ..." : "")}]";
            case { } other when other.GetType() is { IsValueType: false, Namespace: "TsSharp.Lsp.LsProto" } type:
                if (depth > 3) return type.Name;
                var fields = new List<string>();
                foreach (FieldInfo field in fieldsOf(type))
                {
                    if (unwrap(field.GetValue(other)) is { } fieldValue) fields.Add(field.Name + " = " + show(fieldValue, depth + 1));
                }
                return $"{type.Name} {{ {string.Join(", ", fields)} }}";
            case { } other:
                return Convert.ToString(other, CultureInfo.InvariantCulture) ?? "";
        }
    }
}
