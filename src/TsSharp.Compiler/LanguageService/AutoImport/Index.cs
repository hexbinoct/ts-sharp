// Ported from TypeScript v7.1.2: tsc/internal/ls/autoimport/index.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using TsSharp.Ast;
using TsSharp.Core;

namespace TsSharp.LanguageServices.AutoImport;

/// <summary>Named is a constraint for types that can provide their name.</summary>
public interface Named
{
    string Name();
}

/// <summary>
/// Index stores entries with an index mapping uppercase letters to entries whose name
/// starts with that letter, and lowercase letters to entries whose name contains a
/// word starting with that letter.
/// </summary>
public sealed class Index<T> where T : class, Named
{
    internal List<T> entries = [];
    internal Dictionary<int, List<int>> index = [];

    public List<T> Find(string name, bool caseSensitive)
    {
        if (entries.Count == 0 || name.Length == 0)
        {
            return [];
        }
        int firstRune = AutoImportUtil.decodeRune(name, 0, out _);
        if (firstRune == CharUtil.RuneError || !index.TryGetValue(CharUtil.ToUpper(firstRune), out var candidates))
        {
            return [];
        }

        List<T> results = [];
        foreach (int entryIndex in candidates)
        {
            var entry = entries[entryIndex];
            string entryName = entry.Name();
            if (caseSensitive ? entryName == name : StringUtil.EqualFold(entryName, name))
            {
                results.Add(entry);
            }
        }
        return results;
    }

    /// <summary>
    /// SearchWordPrefix returns each entry whose name contains a word beginning with
    /// the first character of 'prefix', and whose name contains all characters
    /// of 'prefix' in order (case-insensitive). The result is not a copy if the prefix is empty.
    /// </summary>
    public List<T> SearchWordPrefix(string prefix)
    {
        if (entries.Count == 0)
        {
            return [];
        }

        if (prefix.Length == 0)
        {
            return entries;
        }

        prefix = StringUtil.GoToLower(prefix);
        int firstRune = AutoImportUtil.decodeRune(prefix, 0, out _);
        if (firstRune == CharUtil.RuneError)
        {
            return [];
        }

        int firstRuneUpper = CharUtil.ToUpper(firstRune);
        int firstRuneLower = CharUtil.ToLower(firstRune);

        // Look up entries that have words starting with this letter
        List<T> results = [];
        search(firstRuneUpper, prefix, results);
        if (firstRuneUpper != firstRuneLower)
        {
            search(firstRuneLower, prefix, results);
        }
        return results;
    }

    /// <summary>Filters entries by checking if they contain all characters in order.</summary>
    private void search(int rune, string prefix, List<T> results)
    {
        if (index.TryGetValue(rune, out var starts))
        {
            foreach (int i in starts)
            {
                var entry = entries[i];
                if (AutoImportUtil.containsCharsInOrder(entry.Name(), prefix))
                {
                    results.Add(entry);
                }
            }
        }
    }

    /// <summary>insertAsWords adds a value to the index keyed by the first letter of each word in its name.</summary>
    internal void insertAsWords(T value)
    {
        string name = value.Name();
        if (name.Length == 0)
        {
            throw new InvalidOperationException("Cannot index entry with empty name");
        }
        int entryIndex = entries.Count;
        entries.Add(value);

        var indices = new ValueListBuilder<int>(stackalloc int[16]);
        var seenRunes = new ValueListBuilder<int>(stackalloc int[16]);
        try
        {
            AutoImportUtil.wordIndices(name, ref indices);
            for (int i = 0; i < indices.Length; i++)
            {
                int firstRune = AutoImportUtil.decodeRune(name, indices[i], out _);
                if (firstRune == CharUtil.RuneError)
                {
                    continue;
                }
                // Name start keyed by uppercase, subsequent word starts by lowercase.
                // (Still set seenRunes in case first character is non-alphabetic)
                firstRune = i == 0 ? CharUtil.ToUpper(firstRune) : CharUtil.ToLower(firstRune);
                if (!seenRunes.AsSpan().Contains(firstRune))
                {
                    ref var starts = ref CollectionsMarshal.GetValueRefOrAddDefault(index, firstRune, out _);
                    (starts ??= []).Add(entryIndex);
                    seenRunes.Append(firstRune);
                }
            }
        }
        finally
        {
            indices.Dispose();
            seenRunes.Dispose();
        }
    }

    /// <summary>Clone creates a new Index containing only entries for which filter returns true.</summary>
    public Index<T> Clone(Func<T, bool> filter)
    {
        var newIdx = new Index<T> { entries = new List<T>(entries.Count), index = new Dictionary<int, List<int>>(index.Count) };

        // Build mapping from old index to new index for filtered entries
        var oldToNew = new int[entries.Count];
        for (int oldIndex = 0; oldIndex < oldToNew.Length; oldIndex++)
        {
            var entry = entries[oldIndex];
            if (filter(entry))
            {
                oldToNew[oldIndex] = newIdx.entries.Count;
                newIdx.entries.Add(entry);
            }
            else
            {
                oldToNew[oldIndex] = -1;
            }
        }

        // Rebuild the index with remapped indices
        foreach (var (rune, oldIndices) in index)
        {
            var newIndices = new List<int>(oldIndices.Count);
            foreach (int oldIndex in oldIndices)
            {
                if (oldToNew[oldIndex] is >= 0 and var newIndex)
                {
                    newIndices.Add(newIndex);
                }
            }
            if (newIndices.Count > 0)
            {
                newIdx.index[rune] = newIndices;
            }
        }

        return newIdx;
    }
}

public static partial class AutoImportUtil
{
    /// <summary>
    /// UTF16: Go: <c>utf8.DecodeRuneInString(text[pos:])</c>. What is not valid UTF-8 there is an error here too: the prefix of
    /// internal names and lone surrogates.
    /// </summary>
    internal static int decodeRune(ReadOnlySpan<char> text, int pos, out int size)
    {
        int rune = CharUtil.CodePointAt(text, pos, out size);
        return rune == AstUtil.InternalSymbolNamePrefixChar || StringUtil.IsSurrogate(rune) ? CharUtil.RuneError : rune;
    }

    /// <summary>
    /// containsCharsInOrder checks if str contains all characters from pattern in order (case-insensitive).
    /// PERF: Go makes lower case copies of both. Here the pattern has to be in lower case (Go's strings.ToLower), and str is
    /// compared character by character, as strings.ToLower converts it.
    /// </summary>
    internal static bool containsCharsInOrder(ReadOnlySpan<char> str, ReadOnlySpan<char> pattern)
    {
        int patternIdx = 0;
        for (int i = 0; i < str.Length;)
        {
            if (patternIdx == pattern.Length)
            {
                return true;
            }
            char c = str[i];
            char p = pattern[patternIdx];
            if ((c | p) < CharUtil.RuneSelf)
            {
                if ((c is >= 'A' and <= 'Z' ? c | 0x20 : c) == p)
                {
                    patternIdx++;
                }
                i++;
                continue;
            }
            int ch = CharUtil.ToLower(decodeRune(str, i, out int size));
            i += size;
            if (ch == decodeRune(pattern, patternIdx, out int patternSize))
            {
                patternIdx += patternSize;
            }
        }
        return patternIdx == pattern.Length;
    }
}
