// Ported from TypeScript v7.1.2: tsc/internal/transformers/tstransforms/importelision_test.go (fakeProgram)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.PackageJsonParsing;
using TsSharp.Symlinks;
using TsSharp.TsOptions;
using TsSharp.TsPath;

namespace TsSharp.Tests.Checking;

/// <summary>Go: fakeProgram, a minimal checker.Program over already parsed files.</summary>
internal sealed class FakeProgram : TsSharp.Checking.Program
{
    internal bool singleThreaded;
    internal CompilerOptions compilerOptions;
    internal SourceFile[] files;
    internal Func<HasFileName, ModuleKind> getEmitModuleFormatOfFile;
    internal Func<HasFileName, ModuleKind> getImpliedNodeFormatForEmit;
    internal Func<HasFileName, string, ModuleKind, ResolvedModule> getResolvedModule;
    internal Func<string, SourceFile> getSourceFile;
    internal Func<string, SourceFile> getSourceFileForResolvedModule;

    public ParsedCommandLine GetRedirectForResolution(HasFileName file) => throw new NotImplementedException("unimplemented");

    public bool SourceFileMayBeEmitted(SourceFile sourceFile, bool forceDtsEmit) => throw new NotImplementedException("unimplemented");

    public ModuleKind GetEmitSyntaxForUsageLocation(HasFileName sourceFile, Node usageLocation) => throw new NotImplementedException("unimplemented");

    public RootedDirectoryPath CommonSourceDirectory() => throw new NotImplementedException("unimplemented");

    public string ContentMapperExtensionForFileName(RootedFilePath fileName) => "";

    public ExtensionRewrite[] ContentMapperExtensionRewrites() => null;

    public ResolvedModule GetResolvedModuleFromModuleSpecifier(HasFileName file, Node moduleSpecifier) => throw new NotImplementedException("unimplemented");

    public bool FileExists(RootedFilePath path) => false;

    public RootedDirectoryPath BaseDirectory() => default;

    public RootedDirectoryPath GetGlobalTypingsCacheLocation() => default;

    public RootedDirectoryPath GetNearestAncestorDirectoryWithPackageJson(RootedDirectoryPath dirname) => default;

    public KnownSymlinks GetSymlinkCache() => null;

    public InfoCacheEntry GetPackageJsonInfo(RootedFilePath pkgJsonPath) => null;

    public RootedFilePath[] GetRedirectTargets(PathKey path) => null;

    public RootedFilePath GetSourceOfProjectReferenceIfOutputIncluded(HasFileName file) => default;

    public SourceOutputAndProjectReference GetProjectReferenceFromSource(PathKey path) => null;

    public Dictionary<string, bool> GetPackagesMap() => null;

    public SourceOutputAndProjectReference GetProjectReferenceFromOutputDts(PathKey path) => null;

    public CaseSensitivity CaseSensitivity() => TsSharp.TsPath.CaseSensitivity.CaseSensitive;

    public CompilerOptions Options() => compilerOptions;

    public SourceFile[] SourceFiles() => files;

    public void BindSourceFiles()
    {
        // Go: a WorkGroup with WorkGroupConcurrency(singleThreaded); the files are bound in order here.
        foreach (var file in files)
        {
            if (!file.IsBound())
            {
                BinderUtil.BindSourceFile(file);
            }
        }
    }

    public ModuleKind GetEmitModuleFormatOfFile(HasFileName sourceFile) => getEmitModuleFormatOfFile(sourceFile);

    public ModuleKind GetImpliedNodeFormatForEmit(HasFileName sourceFile) => getImpliedNodeFormatForEmit(sourceFile);

    public ModuleKind GetDefaultResolutionModeForFile(HasFileName sourceFile) => getEmitModuleFormatOfFile(sourceFile);

    public ModuleKind GetModeForUsageLocation(HasFileName sourceFile, Node location) => getEmitModuleFormatOfFile(sourceFile);

    public ResolvedModule GetResolvedModule(HasFileName currentSourceFile, string moduleReference, ModuleKind mode) => getResolvedModule(currentSourceFile, moduleReference, mode);

    public SourceFile GetSourceFile(RootedFilePath fileName) => getSourceFile(fileName.AsString());

    public SourceFile GetSourceFileForResolvedModule(ResolvedModule resolved) => getSourceFileForResolvedModule(resolved.ResolvedFileName.AsString());

    public SourceFileMetaData GetSourceFileMetaData(PathKey path) => default;

    public Node GetImportHelpersImportSpecifier(PathKey path) => null;

    public (string moduleReference, Node specifier) GetJSXRuntimeImportSpecifier(PathKey path) => ("", null);

    public Dictionary<PathKey, Dictionary<ModeAwareCacheKey, ResolvedModule>> GetResolvedModules() => throw new NotImplementedException("unimplemented");

    public bool IsSourceFileDefaultLibrary(PathKey path) => false;
}
