// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/parsedoptions.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.TsOptions;

/// <summary>Go: <c>type ParsedOptions struct</c>.</summary>
public sealed class ParsedOptions
{
    public CompilerOptions? CompilerOptions; // json:"compilerOptions"
    public TypeAcquisition? TypeAcquisition; // json:"typeAcquisition"

    public RootedFilePath[]? FileNames; // json:"fileNames"
    public ProjectReference[]? ProjectReferences; // json:"projectReferences"
    public Mapper[]? ContentMappers; // json:"contentMappers"

    /// <summary>Go: struct copy (<c>parsedConfig := *p.ParsedConfig</c>).</summary>
    public ParsedOptions ShallowCopy() => (ParsedOptions)MemberwiseClone();

    /// <summary>Go: <c>(*ParsedOptions).Equals</c> — compares parsed configuration values using each option type's equality semantics.</summary>
    public static bool AreEqual(ParsedOptions? p, ParsedOptions? other)
    {
        if (ReferenceEquals(p, other))
        {
            return true;
        }
        if (p is null || other is null)
        {
            return false;
        }
        if (!CompilerOptions.AreEqual(p.CompilerOptions, other.CompilerOptions) ||
            !TypeAcquisition.AreEqual(p.TypeAcquisition, other.TypeAcquisition))
        {
            return false;
        }
        return (p.FileNames is null) == (other.FileNames is null) &&
            p.FileNames.AsSpan().SequenceEqual(other.FileNames.AsSpan()) &&
            (p.ProjectReferences is null) == (other.ProjectReferences is null) &&
            EqualFunc(p.ProjectReferences, other.ProjectReferences, static (a, b) =>
                ReferenceEquals(a, b) || a is not null && b is not null && a.Path == b.Path && a.OriginalPath == b.OriginalPath && a.Circular == b.Circular) &&
            (p.ContentMappers is null) == (other.ContentMappers is null) &&
            EqualFunc(p.ContentMappers, other.ContentMappers, Mapper.AreEqual);
    }

    public bool Equals(ParsedOptions? other) => AreEqual(this, other);

    private static bool EqualFunc<T>(T[]? a, T[]? b, Func<T, T, bool> eq)
    {
        ReadOnlySpan<T> x = a;
        ReadOnlySpan<T> y = b;
        if (x.Length != y.Length)
        {
            return false;
        }
        for (int i = 0; i < x.Length; i++)
        {
            if (!eq(x[i], y[i]))
            {
                return false;
            }
        }
        return true;
    }
}
