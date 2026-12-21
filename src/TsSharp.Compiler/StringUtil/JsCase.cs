// Ported from TypeScript v7.1.2: tsc/internal/stringutil/js_case.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Text;

namespace TsSharp.Core;

public static partial class StringUtil
{
    /// <summary>JavaScript <c>String.prototype.toLowerCase</c> (Unicode 15.1 mappings, Final_Sigma context).</summary>
    public static string ToLowerJS(string str)
    {
        if (ToLowerASCII(str, out string? ascii))
        {
            return ascii;
        }

        var builder = new StringBuilder(str.Length);
        // casedBefore tracks whether the most recent non-Case_Ignorable code point is "cased", which is the
        // backward half of the Final_Sigma context.
        bool casedBefore = false;
        for (int i = 0; i < str.Length;)
        {
            int r = CharUtil.CodePointAt(str, i, out int size);
            i += size;
            if (IsSurrogate(r))
            {
                // A lone surrogate has no case mapping; preserve it verbatim.
                builder.Append((char)r);
            }
            else if (TryGetSpecialCasingMapping(r, out SpecialCasingMapping mapping))
            {
                if (mapping.Condition == SpecialCasingCondition.FinalSigma && IsFinalSigmaContext(casedBefore, str, i))
                {
                    builder.Append(mapping.ConditionalLower);
                }
                else
                {
                    builder.Append(mapping.Lower);
                }
            }
            else
            {
                CharUtil.AppendCodePoint(builder, r);
            }
            if (!IsUnicodeCaseIgnorable(r))
            {
                casedBefore = IsSigmaCased(r);
            }
        }
        return builder.ToString();
    }

    /// <summary>JavaScript <c>String.prototype.toUpperCase</c> (Unicode 15.1 mappings).</summary>
    public static string ToUpperJS(string str)
    {
        if (ToUpperASCII(str, out string? ascii))
        {
            return ascii;
        }

        var builder = new StringBuilder(str.Length);
        for (int i = 0; i < str.Length;)
        {
            int r = CharUtil.CodePointAt(str, i, out int size);
            if (IsSurrogate(r))
            {
                builder.Append(str, i, size);
            }
            else if (TryGetSpecialCasingMapping(r, out SpecialCasingMapping mapping))
            {
                builder.Append(mapping.Upper);
            }
            else
            {
                CharUtil.AppendCodePoint(builder, r);
            }
            i += size;
        }
        return builder.ToString();
    }

    private static bool TryGetSpecialCasingMapping(int r, out SpecialCasingMapping mapping)
    {
        // PERF: Go uses map[rune]specialCasingMapping; we binary-search a sorted key table (same lookup result).
        int index = SpecialCasingMappingKeys.BinarySearch(r);
        if (index >= 0)
        {
            mapping = SpecialCasingMappingValues[index];
            return true;
        }
        mapping = default;
        return false;
    }

    private static bool ToLowerASCII(string str, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? result)
    {
        bool needsMapping = false;
        for (int i = 0; i < str.Length; i++)
        {
            char ch = str[i];
            if (ch >= CharUtil.RuneSelf)
            {
                result = null;
                return false;
            }
            needsMapping = needsMapping || ch is >= 'A' and <= 'Z';
        }
        if (!needsMapping)
        {
            result = str;
            return true;
        }
        result = string.Create(str.Length, str, static (buf, src) =>
        {
            for (int i = 0; i < src.Length; i++)
            {
                char ch = src[i];
                buf[i] = ch is >= 'A' and <= 'Z' ? (char)(ch + ('a' - 'A')) : ch;
            }
        });
        return true;
    }

    private static bool ToUpperASCII(string str, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? result)
    {
        bool needsMapping = false;
        for (int i = 0; i < str.Length; i++)
        {
            char ch = str[i];
            if (ch >= CharUtil.RuneSelf)
            {
                result = null;
                return false;
            }
            needsMapping = needsMapping || ch is >= 'a' and <= 'z';
        }
        if (!needsMapping)
        {
            result = str;
            return true;
        }
        result = string.Create(str.Length, str, static (buf, src) =>
        {
            for (int i = 0; i < src.Length; i++)
            {
                char ch = src[i];
                buf[i] = ch is >= 'a' and <= 'z' ? (char)(ch - ('a' - 'A')) : ch;
            }
        });
        return true;
    }

    /// <summary>
    /// Reports whether a sigma at the current position is in Final_Sigma context: preceded by a cased code point
    /// and not followed by one (skipping Case_Ignorable code points), as in Unicode Table 3-17 / V8 (ICU root).
    /// </summary>
    private static bool IsFinalSigmaContext(bool casedBefore, string str, int afterOffset)
    {
        return casedBefore && !HasSigmaCasedAfter(str, afterOffset);
    }

    private static bool HasSigmaCasedAfter(string str, int start)
    {
        for (int i = start; i < str.Length;)
        {
            int r = CharUtil.CodePointAt(str, i, out int size);
            i += size;
            if (IsUnicodeCaseIgnorable(r))
            {
                continue;
            }
            return IsSigmaCased(r);
        }
        return false;
    }

    private static bool IsSigmaCased(int r) =>
        CharUtil.IsInRangeTable(UnicodeCasedRangesR16, UnicodeCasedRangesR32, r);

    private static bool IsUnicodeCaseIgnorable(int r) =>
        CharUtil.IsInRangeTable(UnicodeCaseIgnorableRangesR16, UnicodeCaseIgnorableRangesR32, r);
}
