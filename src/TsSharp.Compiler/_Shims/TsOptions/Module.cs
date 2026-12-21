// SHIM (lane tsoptions): stands for the module-resolution lane's TsSharp.Module (ResolvedModule, ModuleUtil.ResolveConfig).
// Delete when the real ones land on main.
// Ported from TypeScript v7.1.2: tsc/internal/module/resolver.go, types.go (signatures only)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Module;

/// <summary>Go: <c>module.ResolvedModule</c> (the members tsoptions reads).</summary>
public sealed partial class ResolvedModule
{
    public RootedFilePath ResolvedFileName;

    public bool IsResolved() => !ResolvedFileName.IsEmpty;
}

public static partial class ModuleUtil
{
    /// <summary>Go: <c>module.ResolveConfig</c>.</summary>
    public static ResolvedModule ResolveConfig(string moduleName, RootedFilePath containingFile, IFS fs) =>
        throw new NotImplementedException("port: module/resolver.go:ResolveConfig (needs module lane)");
}
