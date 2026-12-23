// Go: unicode.Is(unicode.Mn, r) and norm.NFD, as far as TypeScript v7.1.2's tsc/internal/ls/lsutil/organizeimports.go uses them.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Text;

namespace TsSharp.Core;

public static partial class CharUtil
{
    /// <summary>Go: <c>unicode.Is(unicode.Mn, r)</c>.</summary>
    public static bool IsNonspacingMark(int r)
    {
        if (r < 0x300)
        {
            return false;
        }
        ReadOnlySpan<int> ranges = NonspacingMarkRanges;
        int i = ranges.BinarySearch(r);
        // Between two entries: inside a range if the next entry is the end of one.
        return i >= 0 || (~i & 1) == 1;
    }

    /// <summary>
    /// The text's canonical decomposition without its nonspacing marks (Go: removeDiacritics: <c>norm.NFD.String</c>, then
    /// dropping what is in <c>unicode.Mn</c>).
    /// </summary>
    /// <remarks>
    /// DIVERGENCE: NFD also puts successive combining characters in a fixed order. All but some twenty of them are
    /// nonspacing marks, which are dropped here, so the order of the rest (one Hangul tone mark or musical symbol after
    /// another, say) is left as it is.
    /// </remarks>
    public static string RemoveDiacritics(string s)
    {
        if (Ascii.IsValid(s))
        {
            return s;
        }
        var result = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length;)
        {
            int r = CodePointAt(s, i, out int size);
            i += size;
            const int HangulBase = 0xAC00;
            if (r < 0xC0)
            {
                result.Append((char)r);
            }
            else if (r is >= HangulBase and <= 0xD7A3)
            {
                // A Hangul syllable is made of a leading consonant, a vowel, and maybe a trailing consonant.
                (int syllable, int trailing) = Math.DivRem(r - HangulBase, 28);
                (int leading, int vowel) = Math.DivRem(syllable, 21);
                result.Append((char)(0x1100 + leading)).Append((char)(0x1161 + vowel));
                if (trailing != 0)
                {
                    result.Append((char)(0x11A7 + trailing));
                }
            }
            else if (UnmarkedFrom.BinarySearch(r) is var index and >= 0)
            {
                int to = UnmarkedTo[index];
                if (to >= 0)
                {
                    Append(result, to);
                    continue;
                }
                foreach (int part in UnmarkedSequences.Slice(~to + 1, UnmarkedSequences[~to]))
                {
                    Append(result, part);
                }
            }
            else if (!IsNonspacingMark(r))
            {
                result.Append(s, i - size, size);
            }
        }
        return result.ToString();

        static void Append(StringBuilder result, int r)
        {
            if (r < 0x10000)
            {
                result.Append((char)r);
            }
            else
            {
                result.Append(char.ConvertFromUtf32(r));
            }
        }
    }
}
