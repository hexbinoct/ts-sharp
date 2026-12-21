// C#-only helpers for the checker port (no Go counterpart): Go builtins that C# lacks.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Collections.Generic;

namespace TsSharp.Checking;

public static partial class CheckerUtil
{
    // Go: len(x), which is 0 for a nil slice or map.
    internal static int len<T>(T[] a) => a == null ? 0 : a.Length;

    internal static int len<T>(List<T> a) => a == null ? 0 : a.Count;

    internal static int len<K, V>(Dictionary<K, V> m) where K : notnull => m == null ? 0 : m.Count;

    internal static int len(string s) => s == null ? 0 : s.Length; // UTF16: Go's len(s) is the UTF-8 length
}
