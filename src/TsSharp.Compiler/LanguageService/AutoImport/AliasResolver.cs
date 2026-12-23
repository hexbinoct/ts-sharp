// Ported from TypeScript v7.1.2: tsc/internal/ls/autoimport/aliasresolver.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.PackageJsonParsing;
using TsSharp.Symlinks;
using TsSharp.TsOptions;
using TsSharp.TsPath;

namespace TsSharp.LanguageServices.AutoImport;

internal readonly record struct pathAndFileName(PathKey path, RootedFilePath fileName);

/// <summary>
/// The program of the checker that extracts the exports of one package.
/// For one checker, so for one thread: Go's cache of the resolved modules is concurrent, here it is not.
/// </summary>
/// <param name="symlinks">Maps from realpath to symlinked path and file name.</param>
internal sealed class aliasResolver(
    SourceFile[] rootFiles,
    Dictionary<PathKey, pathAndFileName> symlinks,
    RegistryCloneHost host,
    IResolver moduleResolver,
    Action<HasFileName, string> onFailedAmbientModuleLookup) : Checking.Program
{
    private static readonly CompilerOptions s_options = new() { NoCheck = Tristate.TSTrue };

    private readonly CaseSensitivity caseSensitivity = host.FS().CaseSensitivity();
    private readonly Dictionary<PathKey, Dictionary<ModeAwareCacheKey, ResolvedModule>> resolvedModules = [];

    public readonly SourceFile[] rootFiles = rootFiles;
    public readonly Dictionary<PathKey, pathAndFileName> symlinks = symlinks;

    public void BindSourceFiles()
    {
        // We will bind as we parse
    }

    public SourceFile[] SourceFiles() => rootFiles;

    public CompilerOptions Options() => s_options;

    public RootedDirectoryPath BaseDirectory() => moduleResolver.BaseDirectory();

    public CaseSensitivity CaseSensitivity() => caseSensitivity;

    public SourceFile GetSourceFile(RootedFilePath fileName) => getSourceFile(fileName, caseSensitivity.PathKey(fileName.AsPath()));

    internal SourceFile getSourceFile(RootedFilePath fileName, PathKey path)
    {
        var file = host.GetSourceFile(fileName, path);
        // file may be null due to symlink/realpath mismatch; see TestAutoImportBuilderFS
        if (file != null)
        {
            BinderUtil.BindSourceFile(file);
        }
        return file;
    }

    public ModuleKind GetDefaultResolutionModeForFile(HasFileName file) => ModuleKind.ESNext;

    public ModuleKind GetEmitModuleFormatOfFile(HasFileName sourceFile) => ModuleKind.ESNext;

    public ModuleKind GetEmitSyntaxForUsageLocation(HasFileName sourceFile, Node usageLocation) => ModuleKind.ESNext;

    public ModuleKind GetImpliedNodeFormatForEmit(HasFileName sourceFile) => ModuleKind.ESNext;

    public ModuleKind GetModeForUsageLocation(HasFileName file, Node moduleSpecifier) => ModuleKind.ESNext;

    public ResolvedModule GetResolvedModule(HasFileName currentSourceFile, string moduleReference, ModuleKind mode)
    {
        if (!resolvedModules.TryGetValue(currentSourceFile.PathKey(), out var cache))
        {
            resolvedModules.Add(currentSourceFile.PathKey(), cache = []);
        }
        var key = new ModeAwareCacheKey(moduleReference, mode);
        if (cache.TryGetValue(key, out var resolved))
        {
            return resolved;
        }
        (resolved, _, _) = moduleResolver.ResolveModuleName(moduleReference, currentSourceFile.FileName(), mode, null);
        cache.Add(key, resolved);
        if (!resolved.IsResolved() && !TsPathUtil.PathIsRelative(moduleReference))
        {
            onFailedAmbientModuleLookup(currentSourceFile, moduleReference);
        }
        return resolved;
    }

    public SourceFile GetSourceFileForResolvedModule(ResolvedModule resolved) => getSourceFile(resolved.ResolvedFileName, resolved.ResolvedPath);

    /// <summary>Only used when producing diagnostics, which hopefully the checker won't do.</summary>
    public Dictionary<PathKey, Dictionary<ModeAwareCacheKey, ResolvedModule>> GetResolvedModules() => null;

    public string ContentMapperExtensionForFileName(RootedFilePath fileName) => "";

    public ExtensionRewrite[] ContentMapperExtensionRewrites() => null;

    public (string moduleReference, Node specifier) GetJSXRuntimeImportSpecifier(PathKey path) => ("", null);

    public bool IsSourceFileDefaultLibrary(PathKey path) => false;

    public Dictionary<string, bool> GetPackagesMap() => null;

    // ---

    private static InvalidOperationException unimplemented() => new("unimplemented");

    public KnownSymlinks GetSymlinkCache() => throw unimplemented();

    public SourceFileMetaData GetSourceFileMetaData(PathKey path) => throw unimplemented();

    public RootedDirectoryPath CommonSourceDirectory() => throw unimplemented();

    public bool FileExists(RootedFilePath fileName) => throw unimplemented();

    public RootedDirectoryPath GetGlobalTypingsCacheLocation() => throw unimplemented();

    public Node GetImportHelpersImportSpecifier(PathKey path) => throw unimplemented();

    public RootedDirectoryPath GetNearestAncestorDirectoryWithPackageJson(RootedDirectoryPath dirname) => throw unimplemented();

    public InfoCacheEntry GetPackageJsonInfo(RootedFilePath pkgJsonPath) => throw unimplemented();

    public SourceOutputAndProjectReference GetProjectReferenceFromOutputDts(PathKey path) => throw unimplemented();

    public SourceOutputAndProjectReference GetProjectReferenceFromSource(PathKey path) => throw unimplemented();

    public ParsedCommandLine GetRedirectForResolution(HasFileName file) => throw unimplemented();

    public RootedFilePath[] GetRedirectTargets(PathKey path) => throw unimplemented();

    public ResolvedModule GetResolvedModuleFromModuleSpecifier(HasFileName file, Node moduleSpecifier) => throw unimplemented();

    public RootedFilePath GetSourceOfProjectReferenceIfOutputIncluded(HasFileName file) => throw unimplemented();

    public bool SourceFileMayBeEmitted(SourceFile sourceFile, bool forceDtsEmit) => throw unimplemented();
}
