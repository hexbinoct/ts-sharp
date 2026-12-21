// Ported from TypeScript v7.1.2: tsc/internal/vfs/vfsmatch/stringer_generated.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Globalization;

namespace TsSharp.Vfs.VfsMatch;

/// <summary>Go: the <c>stringer -type=Usage -trimprefix=Usage</c> output.</summary>
public static class UsageExtensions
{
    private const string UsageName = "FilesDirectoriesExcludeContentMapperInclude";

    private static readonly byte[] s_usageIndex = [0, 5, 16, 23, 43];

    /// <summary>Go: <c>(Usage).String()</c>.</summary>
    public static string String(this Usage i)
    {
        int idx = (int)i - 0;
        if (i < 0 || idx >= s_usageIndex.Length - 1)
        {
            return "Usage(" + ((long)i).ToString(CultureInfo.InvariantCulture) + ")";
        }
        return UsageName[s_usageIndex[idx]..s_usageIndex[idx + 1]];
    }
}
