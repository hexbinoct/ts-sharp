// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/contentmappers.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.ContentMapping;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.TsOptions;

/// <summary>Go: <c>contentMapperResolutionHost</c> (implements module.ResolutionHost once the module lane lands).</summary>
internal sealed class ContentMapperResolutionHost(IFS fs, RootedDirectoryPath currentDirectory)
{
    public IFS FS() => fs;

    public RootedDirectoryPath GetCurrentDirectory() => currentDirectory;
}

public static partial class TsOptionsUtil
{
    /// <summary>
    /// Go: <c>resolveContentMapperManifest</c> — locates packageName as a directory path relative to containingFile or
    /// in node_modules (walking up via node module resolution) and reads its package.json to produce the mapper's
    /// manifest and package directory. It never executes the package. On failure it returns a diagnostic describing
    /// why the mapper could not be resolved; on success the diagnostic is null.
    /// </summary>
    internal static (Manifest manifest, RootedDirectoryPath packageDirectory, Diagnostic? diagnostic) ResolveContentMapperManifest(
        ParseConfigHost host, RootedFilePath containingFile, string packageName) =>
        // Needs module.NewResolver(...).ResolvePackageDirectory and packagejson.Parse (module-resolution lane).
        throw new NotImplementedException("port: tsoptions/contentmappers.go:resolveContentMapperManifest (needs module resolver + packagejson)");
}
