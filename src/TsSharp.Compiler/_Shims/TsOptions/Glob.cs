// SHIM (lane tsoptions): stands for tsc/internal/glob (no lane owns it yet; namespace TsSharp.Globbing because a namespace
// may not share the name of the type Glob). Delete when the real port lands on main.
// Ported from TypeScript v7.1.2: tsc/internal/glob/glob.go (signatures only)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;

namespace TsSharp.Globbing;

/// <summary>Go: <c>glob.Glob</c>.</summary>
public sealed partial class Glob
{
    public bool Match(string input) => throw new NotImplementedException("port: glob/glob.go:Match (unowned)");
}

public static partial class GlobUtil
{
    /// <summary>Go: <c>glob.Parse</c>.</summary>
    public static (Glob? glob, Exception? err) Parse(string pattern) =>
        throw new NotImplementedException("port: glob/glob.go:Parse (unowned)");
}
