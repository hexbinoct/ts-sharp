// C#-only helpers for the checker port (no Go counterpart): Go builtins that C# lacks.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;

namespace TsSharp.Checking;

public static partial class CheckerUtil
{
    // Go: len(x), which is 0 for a nil slice or map.
    internal static int len(NodeSlice a) => a.Length;

    internal static int len<T>(T[] a) => a == null ? 0 : a.Length;

    internal static int len<T>(List<T> a) => a == null ? 0 : a.Count;

    internal static int len<T>(RefList<T> a) where T : class => a == null ? 0 : a.Count;

    internal static int len<K, V>(Dictionary<K, V> m) where K : notnull => m == null ? 0 : m.Count;

    /// <summary>
    /// UTF16: trace events carry Go's node positions, which are UTF-8 byte offsets; ours are UTF-16, so they are
    /// converted with the file's position map (only computed while tracing).
    /// </summary>
    internal static int traceOffset(Node node, int pos) => AstUtil.GetSourceFileOfNode(node).GetPositionMap().UTF16ToUTF8(pos);

    internal static int len(string s) => s == null ? 0 : s.Length; // UTF16: Go's len(s) is the UTF-8 length
}
