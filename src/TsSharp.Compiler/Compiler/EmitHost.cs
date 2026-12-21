// Ported from TypeScript v7.1.2: tsc/internal/compiler/emitHost.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.OutputPathing;
using TsSharp.PackageJsonParsing;
using TsSharp.Printing;
using TsSharp.Symlinks;
using TsSharp.Transformers.Declarations;
using TsSharp.TsOptions;
using TsSharp.TsPath;

namespace TsSharp.Compiling;

/// <summary>Go: <c>compiler.EmitHost</c>. NOTE: EmitHost operations must be thread-safe.</summary>
public interface EmitHost : TsSharp.Printing.EmitHost, DeclarationEmitHost, SourceFileMayBeEmittedHost
{
    new CompilerOptions Options();
    new SourceFile[] SourceFiles();
    new CaseSensitivity CaseSensitivity();
    new RootedDirectoryPath BaseDirectory();
    new RootedDirectoryPath CommonSourceDirectory();
    new bool IsEmitBlocked(RootedFilePath file);
    // Declared by both printer.EmitHost and outputpaths.OutputPathsHost; redeclared so calls are not ambiguous.
    new ExtensionRewrite[] ContentMapperExtensionRewrites();
    new string ContentMapperExtensionForFileName(RootedFilePath fileName);
    // Declared by several of the embedded interfaces (Go satisfies them structurally).
    new SourceOutputAndProjectReference GetProjectReferenceFromSource(PathKey path);
    new bool IsSourceFileFromExternalLibrary(SourceFile file);
}

/// <summary>Go: <c>compiler.emitHost</c>. NOTE: emitHost operations must be thread-safe.</summary>
internal sealed class emitHost : EmitHost
{
    internal Program program;
    internal Func<EmitContext, TsSharp.Checking.EmitResolver> newEmitResolver;

    public ModuleKind GetModeForUsageLocation(HasFileName file, Node moduleSpecifier) =>
        program.GetModeForUsageLocation(file, moduleSpecifier);

    public ResolvedModule GetResolvedModuleFromModuleSpecifier(HasFileName file, Node moduleSpecifier) =>
        program.GetResolvedModuleFromModuleSpecifier(file, moduleSpecifier);

    public ModuleKind GetDefaultResolutionModeForFile(HasFileName file) => program.GetDefaultResolutionModeForFile(file);

    public ModuleKind GetEmitModuleFormatOfFile(HasFileName file) => program.GetEmitModuleFormatOfFile(file);

    public bool FileExists(RootedFilePath path) => program.FileExists(path);

    public RootedDirectoryPath GetGlobalTypingsCacheLocation() => program.GetGlobalTypingsCacheLocation();

    public RootedDirectoryPath GetNearestAncestorDirectoryWithPackageJson(RootedDirectoryPath dirname) =>
        program.GetNearestAncestorDirectoryWithPackageJson(dirname);

    public InfoCacheEntry GetPackageJsonInfo(RootedFilePath pkgJsonPath) => program.GetPackageJsonInfo(pkgJsonPath);

    public RootedFilePath GetSourceOfProjectReferenceIfOutputIncluded(HasFileName file) =>
        program.GetSourceOfProjectReferenceIfOutputIncluded(file);

    public SourceOutputAndProjectReference GetProjectReferenceFromSource(PathKey path) => program.GetProjectReferenceFromSource(path);

    public RootedFilePath[] GetRedirectTargets(PathKey path) => program.GetRedirectTargets(path);

    public TsSharp.Transformers.Declarations.OutputPaths GetOutputPathsFor(SourceFile file, bool forceDtsPaths)
    {
        // TODO: cache
        return OutputPathsUtil.GetOutputPathsFor(file, Options(), this, new ForceEmitPaths { Dts = forceDtsPaths });
    }

    public bool SourceFileMayBeEmitted(SourceFile file, bool forceDtsEmit) =>
        CompilerUtil.sourceFileMayBeEmitted(file, this, forceDtsEmit, false);

    public SourceFile GetSourceFileFromReference(SourceFile origin, FileReference @ref) =>
        program.GetSourceFileFromReference(origin, @ref);

    public CompilerOptions Options() => program.Options();

    public SourceFile[] SourceFiles() => program.SourceFiles();

    public RootedDirectoryPath BaseDirectory() => program.BaseDirectory();

    public RootedDirectoryPath CommonSourceDirectory() => program.CommonSourceDirectory();

    public string ContentMapperExtensionForFileName(RootedFilePath fileName) => program.ContentMapperExtensionForFileName(fileName);

    public ExtensionRewrite[] ContentMapperExtensionRewrites() => program.ContentMapperExtensionRewrites();

    public CaseSensitivity CaseSensitivity() => program.CaseSensitivity();

    public bool IsEmitBlocked(RootedFilePath file) => program.IsEmitBlocked(file);

    public Exception WriteFile(RootedFilePath fileName, string text) => program.Host().FS().WriteFile(fileName, text);

    public TsSharp.Printing.EmitResolver NewEmitResolver(EmitContext emitContext) => newEmitResolver(emitContext);

    public bool IsSourceFileFromExternalLibrary(SourceFile file) => program.IsSourceFileFromExternalLibrary(file);

    public KnownSymlinks GetSymlinkCache() => program.GetSymlinkCache();
}

public static partial class CompilerUtil
{
    /// <summary>Go: <c>compiler.newEmitHost</c>.</summary>
    internal static (emitHost host, Action done) newEmitHost(Context ctx, Program program, SourceFile file)
    {
        var (checker, done) = program.GetTypeCheckerForFile(ctx, file);
        return (new emitHost
        {
            program = program,
            newEmitResolver = checker.NewEmitResolver,
        }, done);
    }
}
