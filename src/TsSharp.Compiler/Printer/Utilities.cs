// Ported from TypeScript v7.1.2: tsc/internal/printer/utilities.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;

namespace TsSharp.Printer;

public static partial class PrinterUtil
{
    // TODO(port): the rest of utilities.go, in Go order, around these functions.

    internal static bool hasLeadingHash(string text)
    {
        return text.Length > 0 && text[0] == '#';
    }

    internal static string removeLeadingHash(string text)
    {
        if (hasLeadingHash(text))
        {
            return text[1..];
        }
        else
        {
            return text;
        }
    }

    internal static string ensureLeadingHash(string text)
    {
        if (hasLeadingHash(text))
        {
            return text;
        }
        else
        {
            return "#" + text;
        }
    }

    public static string FormatGeneratedName(bool privateName, string prefix, string @base, string suffix)
    {
        var name = removeLeadingHash(prefix ?? "") + removeLeadingHash(@base ?? "") + removeLeadingHash(suffix ?? "");
        if (privateName)
        {
            return ensureLeadingHash(name);
        }
        return name;
    }

    internal static int findSpanEndWithEmitContext<T>(EmitContext c, T[] array, Func<EmitContext, T, bool> test, int start)
    {
        var i = start;
        var len = array?.Length ?? 0;
        while (i < len && test(c, array[i]))
        {
            i++;
        }
        return i;
    }

    internal static int findSpanEnd<T>(T[] array, Func<T, bool> test, int start)
    {
        var i = start;
        var len = array?.Length ?? 0;
        while (i < len && test(array[i]))
        {
            i++;
        }
        return i;
    }
}
