// Ported from TypeScript v7.1.2: tsc/internal/modulespecifiers/compare.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;

namespace TsSharp.ModuleSpecifiers;

public static partial class ModuleSpecifiersUtil
{
    /// <summary>Go: <c>modulespecifiers.CountPathComponents</c>.</summary>
    public static int CountPathComponents(string path)
    {
        int initial = 0;
        if (path.StartsWith("./", StringComparison.Ordinal))
        {
            initial = 2;
        }
        return path.AsSpan(initial).Count('/');
    }
}
