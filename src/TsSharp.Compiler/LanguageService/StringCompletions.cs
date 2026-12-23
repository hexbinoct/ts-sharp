// Ported from TypeScript v7.1.2: tsc/internal/ls/string_completions.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
// Only what rename.go uses. The rest is lane M8 L6's.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Printing;

namespace TsSharp.LanguageServices;

public static partial class LanguageServiceUtil
{
    /// <summary>Whether a JSX attribute string, which has no escapes, can hold the value between these quotes.</summary>
    internal static bool jsxAttributeStringCanContain(string value, char quoteChar)
    {
        if (value.Contains(quoteChar))
        {
            return false;
        }
        int amp = value.IndexOf('&');
        if (amp >= 0 && value.IndexOf(';', amp) >= 0)
        {
            return false;
        }
        for (int i = 0; i < value.Length; i++)
        {
            if (!char.IsSurrogate(value[i]))
            {
                continue;
            }
            // UTF16: a lone surrogate, which Go meets as such or as invalid UTF-8.
            if (i + 1 == value.Length || !char.IsSurrogatePair(value[i], value[i + 1]))
            {
                return false;
            }
            i++;
        }
        return true;
    }

    internal static string jsxExpressionContainerText(SourceFile file, UserPreferences preferences, string value) =>
        "{" + LsUtilities.QuoteString(value, LsUtilities.GetQuotePreference(file, preferences).GetQuoteChar()) + "}";

    internal static string jsxAttributeInitializerText(SourceFile file, UserPreferences preferences, string value)
    {
        char quoteChar = LsUtilities.GetQuotePreference(file, preferences) == QuotePreference.Single ? '\'' : '"';
        foreach (char q in (ReadOnlySpan<char>)[quoteChar, quoteChar == '"' ? '\'' : '"'])
        {
            if (jsxAttributeStringCanContain(value, q))
            {
                return q + value + q;
            }
        }
        return jsxExpressionContainerText(file, preferences, value);
    }
}
