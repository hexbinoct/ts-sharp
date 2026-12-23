// Ported from TypeScript v7.1.2: tsc/internal/fourslash/tests/util/util.go,
// tests/getEditsForFileRename_duplicateUnresolvedImports_test.go (itoaSmall)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;

namespace TsSharp.Fourslash;

// The functions of tools/fourslash/handwritten.txt, which the translator leaves to us. It stops when their Go text changes.

internal static partial class Util
{
    /// <summary>Sorts as a client does, so that tests may write the items of a list in any order.</summary>
    private static object[] sortCompletionItems(object[] items)
    {
        var sorted = (object[])items.Clone();
        GoSort.SortStableFunc<object>(sorted, static (a, b) =>
        {
            int bySortText = StringUtil.CompareStringsCaseInsensitiveThenSensitive(sortTextOf(a), sortTextOf(b));
            return bySortText != 0 ? bySortText : StringUtil.CompareStringsCaseInsensitiveThenSensitive(labelOf(a), labelOf(b));
        });
        return sorted;
    }

    private static string sortTextOf(object item) => (item as CompletionItem)?.SortText is { Length: > 0 } sortText ? sortText : Ls.SortTextLocationPriority;

    private static string labelOf(object item) => item switch
    {
        CompletionItem completionItem => completionItem.Label,
        string label => label,
        _ => throw new InvalidOperationException($"unexpected completion item type: {item?.GetType()}"),
    };

    private static object[] getInJSKeywords(object[] keywords) => Array.FindAll(keywords, static item => labelOf(item) is not
        ("enum" or "interface" or "implements" or "private" or "protected" or "public" or "abstract" or "any" or "boolean" or "declare" or "infer" or "is"
        or "keyof" or "module" or "namespace" or "never" or "readonly" or "number" or "object" or "string" or "symbol" or "type" or "unique" or "override"
        or "unknown" or "global" or "bigint"));

    public static object[] ToAny<TItem>(IReadOnlyList<TItem> items)
    {
        var result = new object[items.Count];
        for (int i = 0; i < result.Length; i++) result[i] = items[i]!;
        return result;
    }
}

internal static partial class Tests
{
    private static string itoaSmall(int n) => n.ToString(CultureInfo.InvariantCulture);
}
