// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/enummaps.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Collections.Generic;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.TsOptions;

public static partial class TsOptionsUtil
{
    /// <summary>Go: <c>Libs</c> — the lib names (keys of LibMap), in declaration order.</summary>
    public static string[] Libs => EnumMapsHolder.Libs;

    /// <summary>Go: <c>LibFilesSet</c> — the lib file names (values of LibMap).</summary>
    public static Set<string> LibFilesSet => EnumMapsHolder.LibFilesSet;

    private static class EnumMapsHolder
    {
        internal static readonly string[] Libs = LibMap.KeysSpan.ToArray();
        internal static readonly Set<string> LibFilesSet = CreateLibFilesSet();

        private static Set<string> CreateLibFilesSet()
        {
            var result = new Set<string>(LibMap.Count);
            foreach (object? value in LibMap.Values())
            {
                result.Add((string)value!);
            }
            return result;
        }
    }

    /// <summary>
    /// Go: <c>GetLibFileName</c> — checks if libName is a valid lib name or file name and converts the lib name to the
    /// file name if needed.
    /// </summary>
    public static (string fileName, bool ok) GetLibFileName(string libName)
    {
        libName = TsPathUtil.ToFileNameLowerCase(libName);
        if (LibFilesSet.Has(libName))
        {
            return (libName, true);
        }
        (object? lib, bool ok) = LibMap.Get(libName);
        if (!ok)
        {
            return ("", false);
        }
        return ((string)lib!, true);
    }

    /// <summary>Go: <c>TargetToLibMap</c>.</summary>
    public static Dictionary<ScriptTarget, string> TargetToLibMap() => TargetToLibMapInternal;

    /// <summary>Go: <c>GetDefaultLibFileName</c>.</summary>
    public static string GetDefaultLibFileName(CompilerOptions options)
    {
        if (!TargetToLibMapInternal.TryGetValue(options.GetEmitScriptTarget(), out string? name))
        {
            return "lib.d.ts";
        }
        return name;
    }
}
