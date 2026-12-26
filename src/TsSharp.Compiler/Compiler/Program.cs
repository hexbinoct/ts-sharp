// Ported from TypeScript v7.1.2: tsc/internal/compiler/program.go (lines 1-1079: options, Program, host
// implementations, NewProgram/UpdateProgram/ReuseProgram, checker access, diagnostics collection)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Checking;
using TsSharp.Collections;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.EventTracing;
using TsSharp.Module;
using TsSharp.OutputPathing;
using TsSharp.PackageJsonParsing;

using TsSharp.Symlinks;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.Compiling;

/// <summary>Go: <c>compiler.ProgramOptions</c> (embeds ProgramConfig, ProgramHosts and ProgramFactories; their fields are forwarded).</summary>
public struct ProgramOptions
{
    public ProgramConfig ProgramConfig;
    public ProgramHosts ProgramHosts;
    public ProgramFactories ProgramFactories;

    public ParsedCommandLine Config { readonly get => ProgramConfig.Config; set => ProgramConfig.Config = value; }
    public bool UseSourceOfProjectReference { readonly get => ProgramConfig.UseSourceOfProjectReference; set => ProgramConfig.UseSourceOfProjectReference = value; }
    public Tristate SingleThreaded { readonly get => ProgramConfig.SingleThreaded; set => ProgramConfig.SingleThreaded = value; }
    public RootedDirectoryPath TypingsLocation { readonly get => ProgramConfig.TypingsLocation; set => ProgramConfig.TypingsLocation = value; }
    public string ProjectName { readonly get => ProgramConfig.ProjectName; set => ProgramConfig.ProjectName = value; }
    public bool SkipModuleResolution { readonly get => ProgramConfig.SkipModuleResolution; set => ProgramConfig.SkipModuleResolution = value; }
    public CompilerHost Host { readonly get => ProgramHosts.Host; set => ProgramHosts.Host = value; }
    public Tracing Tracing { readonly get => ProgramHosts.Tracing; set => ProgramHosts.Tracing = value; }
    public Func<Program, CheckerPool> CreateCheckerPool { readonly get => ProgramFactories.CreateCheckerPool; set => ProgramFactories.CreateCheckerPool = value; }
    public Func<ResolverOptions, IResolver> CreateModuleResolver { readonly get => ProgramFactories.CreateModuleResolver; set => ProgramFactories.CreateModuleResolver = value; }
    public Func<SourceFile[], int[]> AssignCheckers { readonly get => ProgramFactories.AssignCheckers; set => ProgramFactories.AssignCheckers = value; }
}

/// <summary>Go: <c>compiler.ProgramConfig</c>.</summary>
public struct ProgramConfig
{
    public ParsedCommandLine Config;
    public bool UseSourceOfProjectReference;
    public Tristate SingleThreaded;
    public RootedDirectoryPath TypingsLocation;
    public string ProjectName;
    /// <summary>SkipModuleResolution avoids all module and type reference resolution while still collecting import metadata needed for emit.</summary>
    public bool SkipModuleResolution;

    /// <summary>Go: <c>(*ProgramConfig).canUseProjectReferenceSource</c>.</summary>
    internal readonly bool canUseProjectReferenceSource() =>
        UseSourceOfProjectReference && !Config.CompilerOptions().DisableSourceOfProjectReferenceRedirect.IsTrue();
}

/// <summary>Go: <c>compiler.ProgramHosts</c>.</summary>
public struct ProgramHosts
{
    public CompilerHost Host;
    public Tracing Tracing;
}

/// <summary>Go: <c>compiler.ProgramFactories</c>.</summary>
public struct ProgramFactories
{
    public Func<Program, CheckerPool> CreateCheckerPool;
    public Func<ResolverOptions, IResolver> CreateModuleResolver;
    /// <summary>
    /// AssignCheckers, for testing, returns the index of the checker for each file of the program, in place of the
    /// usual checker count and assignment.
    /// </summary>
    public Func<SourceFile[], int[]> AssignCheckers;
}

/// <summary>Go: <c>compiler.lazyValue[T]</c>.</summary>
internal sealed class lazyValue<T> where T : class
{
    internal T value;
    private readonly Lock once = new();
    private bool done;
    private int initialized; // Go: atomic.Bool

    /// <summary>Go: <c>(*lazyValue[T]).getValue</c>.</summary>
    internal T getValue(Func<T> compute)
    {
        if (Volatile.Read(ref done))
        {
            return value;
        }
        lock (once)
        {
            if (!done)
            {
                value ??= compute();
                Volatile.Write(ref initialized, 1);
                Volatile.Write(ref done, true);
            }
        }
        return value;
    }

    /// <summary>Go: <c>(*lazyValue[T]).tryReuse</c>.</summary>
    internal void tryReuse(lazyValue<T> from)
    {
        if (Volatile.Read(ref from.initialized) != 0)
        {
            value = from.value;
            Volatile.Write(ref initialized, 1);
        }
    }
}

/// <summary>Go: <c>compiler.packageNamesInfo</c>.</summary>
internal sealed class packageNamesInfo
{
    internal Set<string> resolved;
    internal Set<string> unresolved;
    internal Set<string> deepImportPackages;
}

/// <summary>Go: <c>compiler.Program</c>.</summary>
public sealed partial class Program : TsSharp.Checking.Program, OutputPathsHost, SourceFileMayBeEmittedHost, ProgramLike
{
    internal ProgramConfig opts;
    internal ProgramHosts hosts;
    internal ResolutionData resolutionData;
    internal CheckerPool checkerPool; // always set; used as fallback for project system pools
    internal readonly includeProcessor includeProcessor = new();
    internal Exception moduleResolutionError;

    // compilerCheckerPool is set only when the built-in compiler checker pool is in use
    // (i.e. CreateCheckerPool was not provided). It enables grouped parallel iteration,
    // non-exclusive access for emit, and direct global diagnostics collection.
    internal checkerPool compilerCheckerPool;

    internal CaseSensitivity caseSensitivity;

    /// <summary>Go: the embedded <c>processedFiles</c>; its fields are forwarded below.</summary>
    internal processedFiles processedFiles = new();

    private readonly Lock sourceFilesByNodeIDOnce = new();
    internal Dictionary<ulong, SourceFile> sourceFilesByNodeID;

    internal Tristate usesUriStyleNodeCoreModules;

    internal RootedDirectoryPath commonSourceDirectory;
    private readonly Lock commonSourceDirectoryOnce = new();
    private bool commonSourceDirectoryDone;

    internal readonly SyncMap<SourceFile, Diagnostic[]> declarationDiagnosticCache = new();

    internal List<Diagnostic> programDiagnostics;
    internal Set<PathKey> hasEmitBlockingDiagnostics = new();
    internal List<Diagnostic> contentMapperOptionDiagnostics;

    private readonly Lock sourceFilesToEmitOnce = new();
    private bool sourceFilesToEmitDone;
    internal SourceFile[] sourceFilesToEmit;

    /// <summary>C#-only: null, or those that may not be bound yet. A program that reuses another with bound files has few.</summary>
    private SourceFile[] unboundFiles;
    private volatile bool areFilesBound;

    /// <summary>C#-only: made by the first checker, or that of a program with the same.</summary>
    private Checking.GlobalSymbols globalSymbols;
    private readonly Lock globalSymbolsOnce = new();

    // Cached unresolved imports for ATA
    internal readonly lazyValue<Set<string>> unresolvedImports = new();
    internal readonly lazyValue<KnownSymlinks> knownSymlinks = new();

    // Used by auto-imports
    internal readonly lazyValue<packageNamesInfo> packageNames = new();

    // Used by workspace/symbol
    private readonly Lock hasTSFileOnce = new();
    private bool hasTSFileDone;
    internal bool hasTSFile;

    // Cached map of package names to whether they bundle types
    private readonly Lock packagesMapOnce = new();
    internal Dictionary<string, bool> packagesMap;

    // processedFiles fields (Go struct embedding).
    internal SourceFile[] files { get => processedFiles.files; set => processedFiles.files = value; }
    internal List<DuplicateSourceFile> duplicateSourceFiles => processedFiles.duplicateSourceFiles;
    internal Dictionary<PathKey, SourceFile> filesByPath { get => processedFiles.filesByPath; set => processedFiles.filesByPath = value; }
    internal projectReferenceFileMapper projectReferenceFileMapper => processedFiles.projectReferenceFileMapper;
    internal Set<PathKey> missingFiles => processedFiles.missingFiles;
    internal Dictionary<PathKey, Dictionary<ModeAwareCacheKey, ResolvedModule>> resolvedModules => processedFiles.resolvedModules;
    internal Dictionary<PathKey, Dictionary<ModeAwareCacheKey, ResolvedTypeReferenceDirective>> typeResolutionsInFile => processedFiles.typeResolutionsInFile;
    internal Dictionary<PathKey, SourceFileMetaData> sourceFileMetaDatas => processedFiles.sourceFileMetaDatas;
    internal Dictionary<PathKey, jsxRuntimeImportSpecifier> jsxRuntimeImportSpecifiers { get => processedFiles.jsxRuntimeImportSpecifiers; set => processedFiles.jsxRuntimeImportSpecifiers = value; }
    internal Dictionary<PathKey, Node> importHelpersImportSpecifiers { get => processedFiles.importHelpersImportSpecifiers; set => processedFiles.importHelpersImportSpecifiers = value; }
    internal Dictionary<PathKey, LibFile> libFiles => processedFiles.libFiles;
    internal Set<PathKey> sourceFilesFoundSearchingNodeModules => processedFiles.sourceFilesFoundSearchingNodeModules;
    internal Dictionary<PathKey, List<FileIncludeReason>> fileIncludeReasons => processedFiles.fileIncludeData.fileIncludeReasons;
    internal List<processingDiagnostic> processingDiagnostics => processedFiles.fileIncludeData.processingDiagnostics;
    internal Dictionary<PathKey, RootedFilePath> outputFileToProjectReferenceSource => processedFiles.outputFileToProjectReferenceSource;
    internal Dictionary<PathKey, List<RootedFilePath>> redirectTargetsMap => processedFiles.redirectTargetsMap;
    internal Dictionary<PathKey, redirectsFile> redirectFilesByPath => processedFiles.redirectFilesByPath;
    internal List<Diagnostic> contentMapperDiagnostics => processedFiles.contentMapperDiagnostics;
    internal bool finishedProcessing => processedFiles.finishedProcessing;

    internal void addProcessingDiagnostic(processingDiagnostic d) => processedFiles.fileIncludeData.addProcessingDiagnostic(d);

    /// <summary>FileExists implements checker.Program.</summary>
    public bool FileExists(RootedFilePath path) => Host().FS().FileExists(path);

    /// <summary>BaseDirectory implements checker.Program.</summary>
    public RootedDirectoryPath BaseDirectory() => opts.Config.BaseDirectory();

    public RootedDirectoryPath GetCurrentDirectory() => BaseDirectory();

    public Project ContentMapperProject() => hosts.Host.ContentMapperProject();

    /// <summary>GetGlobalTypingsCacheLocation implements checker.Program.</summary>
    public RootedDirectoryPath GetGlobalTypingsCacheLocation() => opts.TypingsLocation;

    /// <summary>GetNearestAncestorDirectoryWithPackageJson implements checker.Program.</summary>
    public RootedDirectoryPath GetNearestAncestorDirectoryWithPackageJson(RootedDirectoryPath dirname)
    {
        var scoped = newResolver().GetPackageScopeForPath(dirname);
        if (scoped != null && scoped.Exists())
        {
            return scoped.PackageDirectory.AsDirectoryPath();
        }
        return default;
    }

    /// <summary>GetPackageJsonInfo implements checker.Program.</summary>
    public InfoCacheEntry GetPackageJsonInfo(RootedFilePath pkgJsonPath)
    {
        var directory = pkgJsonPath.Directory();
        var scoped = newResolver().GetPackageScopeForPath(directory);
        if (scoped != null && scoped.Exists() && scoped.PackageDirectory.AsDirectoryPath() == directory)
        {
            return scoped;
        }
        return null;
    }

    /// <summary>PackageJsonCacheEntries iterates on all package json cache entries.</summary>
    public void PackageJsonCacheEntries(Func<PathKey, InfoCacheEntry, bool> f) => resolutionData.PackageJsonCacheEntries(f);

    internal DefaultResolver newResolver()
    {
        var host = new compilerResolutionHost { host = hosts.Host, baseDirectory = BaseDirectory() };
        return resolutionData.NewResolver(projectReferenceFileMapper.resolutionHost(host));
    }

    /// <summary>
    /// GetRedirectTargets returns the list of file paths that redirect to the given path. These are files from the same
    /// package (same name@version) installed in different locations.
    /// </summary>
    public RootedFilePath[] GetRedirectTargets(PathKey path) =>
        redirectTargetsMap != null && redirectTargetsMap.TryGetValue(path, out var targets) ? targets.ToArray() : null;

    /// <summary>
    /// Gets the original file that was included in program: this returns original source file name when including
    /// output of project reference, otherwise the same name. Equivalent to originalFileName on SourceFile in Strada.
    /// </summary>
    public RootedFilePath GetSourceOfProjectReferenceIfOutputIncluded(HasFileName file)
    {
        if (outputFileToProjectReferenceSource != null && outputFileToProjectReferenceSource.TryGetValue(file.PathKey(), out var source))
        {
            return source;
        }
        return file.FileName();
    }

    /// <summary>GetProjectReferenceFromSource implements checker.Program.</summary>
    public SourceOutputAndProjectReference GetProjectReferenceFromSource(PathKey path) => projectReferenceFileMapper.getProjectReferenceFromSource(path);

    /// <summary>IsSourceFromProjectReference implements checker.Program.</summary>
    public bool IsSourceFromProjectReference(PathKey path) => projectReferenceFileMapper.isSourceFromProjectReference(path);

    public SourceOutputAndProjectReference GetProjectReferenceFromOutputDts(PathKey path) => projectReferenceFileMapper.getProjectReferenceFromOutputDts(path);

    public (ParsedCommandLine config, bool ok) GetResolvedProjectReferenceFor(PathKey path) => projectReferenceFileMapper.getResolvedReferenceFor(path);

    public ParsedCommandLine GetRedirectForResolution(HasFileName file)
    {
        var (redirect, _) = projectReferenceFileMapper.getRedirectForResolution(file);
        return redirect;
    }

    public RootedFilePath GetParseFileRedirect(RootedFilePath fileName) => getParseFileRedirectByFileName(fileName);

    internal RootedFilePath getParseFileRedirectByFileName(RootedFilePath fileName)
    {
        var (redirect, _) = projectReferenceFileMapper.getParseFileRedirect(AstUtil.NewHasFileName(fileName, caseSensitivity.PathKey(fileName.AsPath())));
        return redirect;
    }

    public ParsedCommandLine[] GetResolvedProjectReferences() => projectReferenceFileMapper.getResolvedProjectReferences();

    public bool RangeResolvedProjectReference(ResolvedProjectReferenceCallback f) => projectReferenceFileMapper.rangeResolvedProjectReference(f);

    public bool RangeResolvedProjectReferenceInChildConfig(ParsedCommandLine childConfig, ResolvedProjectReferenceCallback f) =>
        projectReferenceFileMapper.rangeResolvedProjectReferenceInChildConfig(childConfig, f);

    public CaseSensitivity CaseSensitivity() => caseSensitivity;

    public bool UseCaseSensitiveFileNames() => caseSensitivity == TsPathUtil.CaseSensitive;

    public Tristate UsesUriStyleNodeCoreModules() => usesUriStyleNodeCoreModules;

    /// <summary>This should have similar behavior to 'processSourceFile' without diagnostics or mutation.</summary>
    public SourceFile GetSourceFileFromReference(SourceFile origin, FileReference @ref)
    {
        // TODO: The module loader in corsa is fairly different than strada, it should probably be able to expose this functionality at some point,
        // rather than redoing the logic approximately here, since most of the related logic now lives in module.Resolver
        // Still, without the failed lookup reporting that only the loader does, this isn't terribly complicated

        var fileName = origin.FileName().Directory().ResolveFile(@ref.FileName);
        var supportedExtensionsBase = TsOptionsUtil.GetSupportedExtensions(Options(), CommandLine().ContentMapperExtensions());
        var supportedExtensions = TsOptionsUtil.GetSupportedExtensionsWithJsonIfResolveJsonModule(Options(), supportedExtensionsBase);
        bool allowNonTsExtensions = Options().AllowNonTsExtensions.IsTrue();
        if (fileName.HasExtension())
        {
            if (!allowNonTsExtensions)
            {
                var canonicalFileName = caseSensitivity.PathKey(fileName.AsPath());
                bool supported = CompilerUtil.anyExtensionGroupMatches(supportedExtensions, canonicalFileName);
                if (!supported)
                {
                    return null; // unsupported extensions are forced to fail
                }
            }

            return getSourceFileWithRedirect(fileName, PathKeyForFileName(fileName));
        }
        if (allowNonTsExtensions)
        {
            var extensionless = getSourceFileWithRedirect(fileName, PathKeyForFileName(fileName));
            if (extensionless != null)
            {
                return extensionless;
            }
        }

        // Only try adding extensions from the first supported group (which should be .ts/.tsx/.d.ts)
        foreach (var ext in supportedExtensions[0])
        {
            var fileNameWithExtension = fileName.AppendSuffix(ext);
            var result = getSourceFileWithRedirect(fileNameWithExtension, PathKeyForFileName(fileNameWithExtension));
            if (result != null)
            {
                return result;
            }
        }
        return null;
    }

    /// <summary>Go: <c>(*Program).UpdateProgram</c> — an updated program for which it is known that only the file with the given path has changed.</summary>
    public (Program program, SourceFile newFile, bool reused, Exception err) UpdateProgram(
        Context ctx,
        PathKey changedFilePath,
        CompilerHost newHost,
        Func<Program, CheckerPool> createCheckerPool,
        Func<ResolverOptions, IResolver> createModuleResolver)
    {
        if (ctx.Err() is { } err0)
        {
            return (null, null, false, err0);
        }
        var (result, newFile, reused) = ReuseProgram(changedFilePath, newHost, createCheckerPool, createModuleResolver);
        if (reused)
        {
            return (result, newFile, true, null);
        }
        var options = new ProgramOptions
        {
            ProgramConfig = opts,
            Host = newHost,
            CreateCheckerPool = createCheckerPool,
            CreateModuleResolver = createModuleResolver,
        };
        var (program, err) = CompilerUtil.NewProgram(ctx, options);
        return (program, newFile, false, err);
    }

    /// <summary>
    /// Go: <c>(*Program).ReuseProgram</c> — attempts to produce a new program by replacing only changedFilePath in place,
    /// reusing the rest of p. It returns (newProgram, newFile, true) on success, or (null, newFile, false) when the file
    /// cannot be replaced in place.
    /// </summary>
    public (Program program, SourceFile newFile, bool reused) ReuseProgram(
        PathKey changedFilePath,
        CompilerHost newHost,
        Func<Program, CheckerPool> createCheckerPool,
        Func<ResolverOptions, IResolver> createModuleResolver)
    {
        filesByPath.TryGetValue(changedFilePath, out var oldFile);
        SourceFile newFile;
        SourceFile[] oldSupplementalFiles = null;
        SourceFile[] newSupplementalFiles = null;
        if (oldFile.ContentMapper() != "")
        {
            // Content-mapped files are produced by running an external transform, which a plain reparse can't
            // reproduce. Re-run the transform through the host; any failure (or a missing file) falls back to
            // a full rebuild so the file loader's failure policy runs.
            var mapper = GetContentMapper(oldFile);
            var (files, transformErr) = newHost.GetContentMappedSourceFiles(oldFile.ParseOptions(), mapper);
            newFile = files.Canonical;
            if (transformErr != null)
            {
                return (null, null, false);
            }

            oldSupplementalFiles = oldFile.SupplementalSourceFiles();
            newSupplementalFiles = files.Supplemental;
        }
        else
        {
            newFile = newHost.GetSourceFile(oldFile.ParseOptions());
        }

        // If this file is part of a package redirect group (same package installed in multiple
        // node_modules locations), we need to rebuild the program because the redirect targets
        // might need recalculation.
        bool inRedirectFiles = redirectFilesByPath != null && redirectFilesByPath.ContainsKey(changedFilePath);
        bool isRedirectTarget = redirectTargetsMap != null && redirectTargetsMap.ContainsKey(changedFilePath);
        if (inRedirectFiles || isRedirectTarget)
        {
            return (null, newFile, false);
        }

        if (moduleResolutionError != null || !canReplaceFileInProgram(oldFile, newFile))
        {
            return (null, newFile, false);
        }
        if (!hasSameSyntheticImports(oldFile, newFile))
        {
            return (null, newFile, false);
        }
        if ((oldSupplementalFiles?.Length ?? 0) != (newSupplementalFiles?.Length ?? 0))
        {
            return (null, newFile, false);
        }
        for (int i = 0; i < (oldSupplementalFiles?.Length ?? 0); i++)
        {
            var oldSupplemental = oldSupplementalFiles[i];
            var newSupplemental = newSupplementalFiles[i];
            if (oldSupplemental.PathKey() != newSupplemental.PathKey() ||
                !canReplaceFileInProgram(oldSupplemental, newSupplemental))
            {
                return (null, newFile, false);
            }
            if (!hasSameSyntheticImports(oldSupplemental, newSupplemental))
            {
                return (null, newFile, false);
            }
        }
        // TODO: reverify compiler options when config has changed?
        var result = new Program
        {
            opts = opts,
            hosts = new ProgramHosts { Host = newHost },
            resolutionData = resolutionData.Clone(),
            caseSensitivity = caseSensitivity,
            processedFiles = processedFiles.Clone(),
            usesUriStyleNodeCoreModules = usesUriStyleNodeCoreModules,
            programDiagnostics = programDiagnostics,
            hasEmitBlockingDiagnostics = hasEmitBlockingDiagnostics,
            contentMapperOptionDiagnostics = contentMapperOptionDiagnostics == null ? null : new List<Diagnostic>(contentMapperOptionDiagnostics),
        };
        result.unresolvedImports.tryReuse(unresolvedImports);
        result.knownSymlinks.tryReuse(knownSymlinks);
        result.packageNames.tryReuse(packageNames);
        // PERF: Go compares the paths, for which it has to look into each file.
        int index = Array.IndexOf(result.files, oldFile);
        if (index < 0)
        {
            index = Array.FindIndex(result.files, file => file.PathKey() == newFile.PathKey());
        }
        result.files = (SourceFile[])result.files.Clone();
        result.files[index] = newFile;
        result.filesByPath = new Dictionary<PathKey, SourceFile>(result.filesByPath);
        result.filesByPath[newFile.PathKey()] = newFile;
        if (oldSupplementalFiles is { Length: > 0 })
        {
            for (int i = 0; i < oldSupplementalFiles.Length; i++)
            {
                var oldSupplemental = oldSupplementalFiles[i];
                var newSupplemental = newSupplementalFiles[i];
                int supplementalIndex = Array.FindIndex(result.files, file => file == oldSupplemental);
                result.files[supplementalIndex] = newSupplemental;
                result.filesByPath[newSupplemental.PathKey()] = newSupplemental;
            }
        }
        result.replaceSyntheticImports(newFile, newSupplementalFiles);
        if (areFilesBound)
        {
            result.unboundFiles = [newFile, .. newSupplementalFiles ?? []];
            if (newSupplementalFiles is not { Length: > 0 } && Volatile.Read(ref globalSymbols) is { } same && !Checking.GlobalSymbols.HasGlobals(oldFile))
            {
                BinderUtil.BindSourceFile(newFile);
                if (!Checking.GlobalSymbols.HasGlobals(newFile))
                {
                    result.globalSymbols = same;
                }
            }
        }
        result.initCheckerPool(createCheckerPool, null);
        return (result, newFile, true);
    }

    internal void initCheckerPool(Func<Program, CheckerPool> create, Func<SourceFile[], int[]> assign)
    {
        if (!finishedProcessing)
        {
            throw new InvalidOperationException("Program must finish processing files before initializing checker pool");
        }

        if (create != null)
        {
            checkerPool = create(this);
        }
        else
        {
            var pool = CompilerUtil.newCheckerPoolWithAssignment(this, hosts.Tracing, assign);
            checkerPool = pool;
            compilerCheckerPool = pool;
        }
    }

    /// <summary>GetCheckerPool returns the checker pool associated with this program.</summary>
    public CheckerPool GetCheckerPool() => checkerPool;

    internal bool canReplaceFileInProgram(SourceFile file1, SourceFile file2)
    {
        return file2 != null &&
            CompilerUtil.equalParseOptions(file1.ParseOptions(), file2.ParseOptions()) &&
            file1.VirtualFileName() == file2.VirtualFileName() &&
            file1.ScriptKind == file2.ScriptKind &&
            AstUtil.IsExternalOrCommonJSModule(file1) == AstUtil.IsExternalOrCommonJSModule(file2) &&
            file1.UsesUriStyleNodeCoreModules == file2.UsesUriStyleNodeCoreModules &&
            CompilerUtil.equalFunc(file1.Imports(), file2.Imports(), (n1, n2) =>
                CompilerUtil.equalModuleSpecifiers(n1, n2) &&
                GetModeForUsageLocation(file1, n1) == GetModeForUsageLocation(file2, n2) &&
                AstUtil.IsSourcePhaseImport(n1.Parent) == AstUtil.IsSourcePhaseImport(n2.Parent)) &&
            CompilerUtil.equalFunc(file1.ModuleAugmentations?.ToArray(), file2.ModuleAugmentations?.ToArray(), CompilerUtil.equalModuleAugmentationNames) &&
            CompilerUtil.equalFunc(file1.AmbientModuleNames?.ToArray(), file2.AmbientModuleNames?.ToArray(), static (a, b) => a == b) &&
            CompilerUtil.equalFunc(file1.ReferencedFiles?.ToArray(), file2.ReferencedFiles?.ToArray(), CompilerUtil.equalFileReferences) &&
            CompilerUtil.equalFunc(file1.TypeReferenceDirectives?.ToArray(), file2.TypeReferenceDirectives?.ToArray(), CompilerUtil.equalFileReferences) &&
            CompilerUtil.equalFunc(file1.LibReferenceDirectives?.ToArray(), file2.LibReferenceDirectives?.ToArray(), CompilerUtil.equalFileReferences) &&
            CompilerUtil.equalCheckJSDirectives(file1.CheckJsDirective, file2.CheckJsDirective);
    }

    /// <summary>
    /// hasSameSyntheticImports reports whether newFile needs the same synthetic tslib and JSX runtime imports that
    /// oldFile was loaded with. Their resolutions don't depend on file contents, so a program can be reused across the
    /// edit when they match.
    /// </summary>
    internal bool hasSameSyntheticImports(SourceFile oldFile, SourceFile newFile)
    {
        Node oldHelpers = null;
        importHelpersImportSpecifiers?.TryGetValue(oldFile.PathKey(), out oldHelpers);
        if ((oldHelpers != null) != needsImportHelpersImportSpecifier(newFile))
        {
            return false;
        }
        string oldJSXRuntimeImport = "";
        jsxRuntimeImportSpecifier jsxImport = null;
        jsxRuntimeImportSpecifiers?.TryGetValue(oldFile.PathKey(), out jsxImport);
        if (jsxImport != null)
        {
            oldJSXRuntimeImport = jsxImport.moduleReference;
        }
        return oldJSXRuntimeImport == jsxRuntimeImportSpecifierFor(newFile);
    }

    /// <summary>
    /// replaceSyntheticImports recreates the synthetic imports of replaced files, as the existing ones are parented to
    /// the old versions of those files.
    /// </summary>
    internal void replaceSyntheticImports(SourceFile newFile, SourceFile[] newSupplementalFiles)
    {
        var factory = new NodeFactory();
        bool clonedImportHelpers = false;
        bool clonedJSXRuntime = false;
        var all = new List<SourceFile> { newFile };
        if (newSupplementalFiles != null) all.AddRange(newSupplementalFiles);
        foreach (var file in all)
        {
            var path = file.PathKey();
            if (importHelpersImportSpecifiers != null && importHelpersImportSpecifiers.TryGetValue(path, out var helpers) && helpers != null)
            {
                if (!clonedImportHelpers)
                {
                    importHelpersImportSpecifiers = new Dictionary<PathKey, Node>(importHelpersImportSpecifiers);
                    clonedImportHelpers = true;
                }
                importHelpersImportSpecifiers[path] = CompilerUtil.newSyntheticImport(factory, fileLoader.externalHelpersModuleNameText, file);
            }
            if (jsxRuntimeImportSpecifiers != null && jsxRuntimeImportSpecifiers.TryGetValue(path, out var jsxImport) && jsxImport != null)
            {
                if (!clonedJSXRuntime)
                {
                    jsxRuntimeImportSpecifiers = new Dictionary<PathKey, jsxRuntimeImportSpecifier>(jsxRuntimeImportSpecifiers);
                    clonedJSXRuntime = true;
                }
                jsxRuntimeImportSpecifiers[path] = new jsxRuntimeImportSpecifier
                {
                    moduleReference = jsxImport.moduleReference,
                    specifier = CompilerUtil.newSyntheticImport(factory, jsxImport.moduleReference, file),
                };
            }
        }
    }

    internal bool needsImportHelpersImportSpecifier(SourceFile file)
    {
        var (redirect, _) = projectReferenceFileMapper.getRedirectForResolution(file);
        var optionsForFile = ModuleUtil.GetCompilerOptionsWithRedirect(opts.Config.CompilerOptions(), redirect);
        if (!optionsForFile.ImportHelpers.IsTrue())
        {
            return false;
        }
        bool isJavaScriptFile = AstUtil.IsSourceFileJS(file);
        bool isExternalModuleFile = AstUtil.IsExternalModule(file);
        if (!isJavaScriptFile && (file.IsDeclarationFile || (!optionsForFile.GetIsolatedModules() && !isExternalModuleFile)))
        {
            return false;
        }
        return true;
    }

    /// <summary>Go: <c>(*Program).jsxRuntimeImportSpecifier</c> (renamed: a field has the Go name).</summary>
    internal string jsxRuntimeImportSpecifierFor(SourceFile file)
    {
        if (!AstUtil.IsSourceFileJS(file) && file.ScriptKind != ScriptKind.TSX)
        {
            return "";
        }
        var (redirect, _) = projectReferenceFileMapper.getRedirectForResolution(file);
        var optionsForFile = ModuleUtil.GetCompilerOptionsWithRedirect(opts.Config.CompilerOptions(), redirect);
        return AstUtil.GetJSXRuntimeImport(AstUtil.GetJSXImplicitImportBase(optionsForFile, file), optionsForFile) ?? "";
    }

    public SourceFile[] SourceFiles() => files;

    public DuplicateSourceFile[] DuplicateSourceFiles() => duplicateSourceFiles?.ToArray();

    public CompilerOptions Options() => opts.Config.CompilerOptions();

    /// <summary>
    /// GetContentMapper returns the content mapper that produced the given source file, or null if the file was not
    /// produced by a content mapper.
    /// </summary>
    public Mapper GetContentMapper(SourceFile file)
    {
        if (file.ContentMapper() == "")
        {
            return null;
        }
        var mapper = projectReferenceFileMapper.getContentMapperConfigForSource(file.PathKey()).GetContentMapperForFileName(file.FileName());
        if (mapper != null && mapper.Identity() == file.ContentMapper())
        {
            return mapper;
        }
        return null;
    }

    public string ContentMapperExtensionForFileName(RootedFilePath fileName) =>
        projectReferenceFileMapper.getContentMapperConfigForSource(caseSensitivity.PathKey(fileName.AsPath())).ContentMapperExtensionForFileName(fileName);

    public ExtensionRewrite[] ContentMapperExtensionRewrites() => opts.Config.ContentMapperExtensionRewrites();

    public ParsedCommandLine CommandLine() => opts.Config;

    public CompilerHost Host() => hosts.Host;

    public Tracing Tracing() => hosts.Tracing;

    public Diagnostic[] GetConfigFileParsingDiagnostics() => opts.Config.GetConfigFileParsingDiagnostics();

    /// <summary>GetUnresolvedImports returns the unresolved imports for this program. The result is cached and computed only once.</summary>
    public Set<string> GetUnresolvedImports() => unresolvedImports.getValue(extractUnresolvedImports);

    internal Set<string> extractUnresolvedImports()
    {
        var unresolvedSet = new Set<string>();

        foreach (var sourceFile in files)
        {
            var unresolved = extractUnresolvedImportsFromSourceFile(sourceFile);
            foreach (var imp in unresolved ?? [])
            {
                unresolvedSet.Add(imp);
            }
        }

        return unresolvedSet;
    }

    internal List<string> extractUnresolvedImportsFromSourceFile(SourceFile file)
    {
        List<string> result = null;

        if (resolvedModules.TryGetValue(file.PathKey(), out var resolutions) && resolutions != null)
        {
            foreach (var (cacheKey, resolution) in resolutions)
            {
                bool resolved = resolution.IsResolved();
                if ((!resolved || !TsPathUtil.ExtensionIsOneOf(resolution.Extension, TsPathUtil.SupportedTSExtensionsWithJsonFlat)) &&
                    !TsPathUtil.IsExternalModuleNameRelative(cacheKey.Name))
                {
                    (result ??= []).Add(cacheKey.Name);
                }
            }
        }

        return result;
    }

    public bool SingleThreaded() => opts.SingleThreaded.DefaultIfUnknown(Options().SingleThreaded).IsTrue();

    public void BindSourceFiles() => bindSourceFiles(Context.Background);

    /// <summary>C#-only: implements checker.Program.</summary>
    public Checking.GlobalSymbols GlobalSymbols()
    {
        if (Volatile.Read(ref globalSymbols) is { } result)
        {
            return result;
        }
        lock (globalSymbolsOnce)
        {
            if (globalSymbols == null)
            {
                Volatile.Write(ref globalSymbols, Checking.GlobalSymbols.Create(files));
            }
            return globalSymbols;
        }
    }

    internal void bindSourceFiles(Context ctx)
    {
        if (areFilesBound)
        {
            return;
        }
        var wg = CoreUtil.NewWorkGroup(CoreUtil.WorkGroupConcurrency(SingleThreaded()));
        foreach (var file in unboundFiles ?? files)
        {
            if (ctx.Err() != null)
            {
                break;
            }
            if (!file.IsBound())
            {
                wg.Queue(() =>
                {
                    if (ctx.Err() != null)
                    {
                        return;
                    }
                    Action traceDone = hosts.Tracing?.Push(Phase.Bind, "bindSourceFile", new Dictionary<string, object> { ["path"] = file.PathKey().AsString() }, true);
                    try
                    {
                        BinderUtil.BindSourceFile(file);
                    }
                    finally
                    {
                        traceDone?.Invoke();
                    }
                });
            }
        }
        wg.RunAndWait();
        if (ctx.Err() == null)
        {
            areFilesBound = true;
        }
    }

    /// <summary>Return the type checker associated with the program.</summary>
    public (Checker checker, Action done) GetTypeChecker(Context ctx)
    {
        if (compilerCheckerPool != null)
        {
            return compilerCheckerPool.getCheckerNonExclusive();
        }
        return checkerPool.GetChecker(ctx, null);
    }

    public void ForEachCheckerParallel(Action<int, Checker> cb)
    {
        compilerCheckerPool?.forEachCheckerParallel(cb);
    }

    /// <summary>
    /// Return a checker for the given file. We may have multiple checkers in concurrent scenarios and this method
    /// returns the checker that was tasked with checking the file. Note that it isn't possible to mix types obtained
    /// from different checkers, so only non-type data (such as diagnostics or string representations of types) should
    /// be obtained from checkers returned by this method.
    /// </summary>
    public (Checker checker, Action done) GetTypeCheckerForFile(Context ctx, SourceFile file)
    {
        if (compilerCheckerPool != null)
        {
            return compilerCheckerPool.getCheckerForFileNonExclusive(file);
        }
        return checkerPool.GetChecker(ctx, file);
    }

    /// <summary>
    /// Return a checker for the given file, locked to the current thread to prevent data races from multiple threads
    /// accessing the same checker. The lock will be released when the `done` function is called.
    /// </summary>
    public (Checker checker, Action done) GetTypeCheckerForFileExclusive(Context ctx, SourceFile file)
    {
        if (compilerCheckerPool != null)
        {
            return compilerCheckerPool.getCheckerForFileExclusive(ctx, file);
        }
        return checkerPool.GetChecker(ctx, file);
    }

    public ResolvedModule GetResolvedModule(HasFileName file, string moduleReference, ModuleKind mode)
    {
        if (resolvedModules.TryGetValue(file.PathKey(), out var resolutions) && resolutions != null)
        {
            if (resolutions.TryGetValue(new ModeAwareCacheKey(moduleReference, mode), out var resolved))
            {
                return resolved;
            }
        }
        return null;
    }

    public ResolvedModule GetResolvedModuleFromModuleSpecifier(HasFileName file, Node moduleSpecifier)
    {
        if (!AstUtil.IsStringLiteralLike(moduleSpecifier))
        {
            throw new InvalidOperationException("moduleSpecifier must be a StringLiteralLike");
        }
        if (AstUtil.IsSourcePhaseImport(moduleSpecifier.Parent))
        {
            return null;
        }
        var mode = GetModeForUsageLocation(file, moduleSpecifier);
        return GetResolvedModule(file, moduleSpecifier.Text(), mode);
    }

    public Dictionary<PathKey, Dictionary<ModeAwareCacheKey, ResolvedModule>> GetResolvedModules() => resolvedModules;

    public Exception ModuleResolutionError() => moduleResolutionError;

    /// <summary>
    /// GetPackagesMap returns a lazily-cached map of package names to whether they bundle types. This is used by
    /// incremental diagnostic repopulation.
    /// </summary>
    public Dictionary<string, bool> GetPackagesMap()
    {
        lock (packagesMapOnce)
        {
            if (packagesMap == null)
            {
                var map = new Dictionary<string, bool>();
                foreach (var resolvedModulesInFile in resolvedModules.Values)
                {
                    if (resolvedModulesInFile == null) continue;
                    foreach (var mod in resolvedModulesInFile.Values)
                    {
                        if (!string.IsNullOrEmpty(mod.PackageId.Name))
                        {
                            map.TryGetValue(mod.PackageId.Name, out bool existing);
                            map[mod.PackageId.Name] = existing || mod.Extension == TsPathUtil.ExtensionDts;
                        }
                    }
                }
                packagesMap = map;
            }
            return packagesMap;
        }
    }

    /// <summary>
    /// collectDiagnostics collects diagnostics from a single file or all files. If sourceFile is non-null, returns
    /// diagnostics for just that file; otherwise for all files in the program.
    /// </summary>
    internal Diagnostic[] collectDiagnostics(Context ctx, SourceFile sourceFile, bool concurrent, Func<Context, SourceFile, Diagnostic[]> collect)
    {
        Diagnostic[] result;
        if (sourceFile != null)
        {
            result = collect(ctx, sourceFile);
        }
        else
        {
            var diagnostics = collectDiagnosticsFromFiles(ctx, files, concurrent, collect);
            result = CompilerUtil.concat(diagnostics);
        }
        return CompilerUtil.filterAndSortDiagnostics(result);
    }

    internal Diagnostic[][] collectDiagnosticsFromFiles(Context ctx, SourceFile[] sourceFiles, bool concurrent, Func<Context, SourceFile, Diagnostic[]> collect)
    {
        var diagnostics = new Diagnostic[sourceFiles.Length][];
        var wg = CoreUtil.NewWorkGroup(CoreUtil.WorkGroupConcurrency(!concurrent || SingleThreaded()));
        for (int i = 0; i < sourceFiles.Length; i++)
        {
            if (ctx.Err() != null)
            {
                break;
            }
            int index = i;
            var file = sourceFiles[i];
            wg.Queue(() =>
            {
                if (ctx.Err() != null)
                {
                    return;
                }
                diagnostics[index] = collect(ctx, file);
            });
        }
        wg.RunAndWait();
        return diagnostics;
    }

    /// <summary>
    /// collectCheckerDiagnostics collects diagnostics from a single file or all files, using a callback that receives
    /// the checker for each file. When the checker pool supports grouped iteration (compiler pool), files are grouped
    /// by checker and processed in parallel with one task per checker, reducing contention and improving cache
    /// locality. Otherwise, falls back to per-file concurrent collection.
    /// </summary>
    internal Diagnostic[] collectCheckerDiagnostics(Context ctx, SourceFile sourceFile, Func<Context, Checker, SourceFile, Diagnostic[]> collect)
    {
        if (ctx.Err() != null)
        {
            return null;
        }
        if (sourceFile != null)
        {
            if (SkipTypeChecking(sourceFile, false))
            {
                return null;
            }
            var (c, done) = GetTypeCheckerForFileExclusive(ctx, sourceFile);
            try
            {
                if (ctx.Err() != null)
                {
                    return null;
                }
                var result = collect(ctx, c, sourceFile);
                return CompilerUtil.filterAndSortDiagnostics(result);
            }
            finally
            {
                done();
            }
        }
        return CompilerUtil.filterAndSortDiagnostics(CompilerUtil.concat(collectCheckerDiagnosticsFromFiles(ctx, files, collect)));
    }

    /// <summary>collectCheckerDiagnosticsFromFiles collects checker diagnostics for a list of files.</summary>
    internal Diagnostic[][] collectCheckerDiagnosticsFromFiles(Context ctx, SourceFile[] sourceFiles, Func<Context, Checker, SourceFile, Diagnostic[]> collect)
    {
        var diagnostics = new Diagnostic[sourceFiles.Length][];
        if (compilerCheckerPool != null)
        {
            compilerCheckerPool.forEachCheckerGroupDo(ctx, sourceFiles, SingleThreaded(), (c, fileIndex, file) =>
            {
                diagnostics[fileIndex] = collect(ctx, c, file);
            });
        }
        else
        {
            var wg = CoreUtil.NewWorkGroup(CoreUtil.WorkGroupConcurrency(SingleThreaded()));
            for (int i = 0; i < sourceFiles.Length; i++)
            {
                if (ctx.Err() != null)
                {
                    break;
                }
                var file = sourceFiles[i];
                if (SkipTypeChecking(file, false))
                {
                    continue;
                }
                int index = i;
                wg.Queue(() =>
                {
                    if (ctx.Err() != null)
                    {
                        return;
                    }
                    var (c, done) = checkerPool.GetChecker(ctx, file);
                    try
                    {
                        if (ctx.Err() != null)
                        {
                            return;
                        }
                        diagnostics[index] = collect(ctx, c, file);
                    }
                    finally
                    {
                        done();
                    }
                });
            }
            wg.RunAndWait();
        }
        return diagnostics;
    }

    public Diagnostic[] GetSyntacticDiagnostics(Context ctx, SourceFile sourceFile) =>
        collectDiagnostics(ctx, sourceFile, false /*concurrent*/, (_, file) =>
        {
            var diags = new List<Diagnostic>();
            diags.AddRange(file.Diagnostics() ?? []);
            diags.AddRange(file.JSDiagnostics() ?? []);
            var diagnostic = getContentMapperModuleFormatDiagnostic(file);
            if (diagnostic != null)
            {
                diags.Add(diagnostic);
            }
            // For JS files that won't be checked by the checker (no checkJs/ts-check), we need
            // program-level syntactic checks that require compiler options. This mirrors Strada's
            // getJSSyntacticDiagnosticsForFile in program.ts.
            if (AstUtil.IsSourceFileJS(file) && !AstUtil.IsCheckJSEnabledForFile(file, Options()))
            {
                diags.AddRange(CompilerUtil.getAdditionalJSSyntacticDiagnostics(file, Options()) ?? []);
            }
            return diags.ToArray();
        });

    internal Diagnostic getContentMapperModuleFormatDiagnostic(SourceFile file)
    {
        if (file.IsContentMapperFailureStub() || file.IsContentMapperSupplemental() || AstUtil.IsJsonSourceFile(file))
        {
            return null;
        }
        var mapper = GetContentMapper(file);
        if (mapper == null)
        {
            return null;
        }
        var options = Options();
        OutputPathsHost host = this;
        var config = GetRedirectForResolution(file);
        if (config != null)
        {
            options = config.CompilerOptions();
            host = config;
        }
        // Declaration paths depend on the complete source graph, so validate here rather than during loading.
        var declarationPath = OutputPathsUtil.GetOutputDeclarationFileNameWorker(file.FileName(), options, host);
        var virtualFileName = file.VirtualFileName();
        if (getContentMappedFileModuleFormat(virtualFileName) == getContentMappedFileModuleFormat(declarationPath))
        {
            return null;
        }
        return AstUtil.NewDiagnostic(file, new TextRange(0, 0),
            Diagnostics.The_content_mapper_0_returned_virtual_extension_1_whose_module_format_does_not_match_declaration_output_2,
            mapper.DiagnosticName(), virtualFileName.Extension(), declarationPath.BaseName());
    }

    internal ModuleKind getContentMappedFileModuleFormat(RootedFilePath fileName)
    {
        string packageJsonType = "";
        if (!opts.SkipModuleResolution)
        {
            var scope = newResolver().GetPackageScopeForPath(fileName.Directory());
            if (scope.Exists())
            {
                (packageJsonType, _) = scope.Contents.Type.GetValue();
            }
        }
        return AstUtil.GetImpliedNodeFormatForFile(fileName, packageJsonType ?? "");
    }

    public Diagnostic[] GetBindDiagnostics(Context ctx, SourceFile sourceFile)
    {
        if (ctx.Err() != null)
        {
            return null;
        }
        if (sourceFile != null)
        {
            BinderUtil.BindSourceFile(sourceFile);
        }
        else
        {
            bindSourceFiles(ctx);
        }
        return collectDiagnostics(ctx, sourceFile, false /*concurrent*/, static (_, file) => file.BindDiagnostics());
    }

    public Diagnostic[] GetSemanticDiagnostics(Context ctx, SourceFile sourceFile) =>
        collectCheckerDiagnostics(ctx, sourceFile, getSemanticDiagnosticsWithChecker);

    /// <summary>
    /// GetSemanticDiagnosticsForIncremental includes newly discovered globals in each file's cached diagnostics and
    /// leaves noEmit filtering to the builder.
    /// </summary>
    public Dictionary<SourceFile, Diagnostic[]> GetSemanticDiagnosticsForIncremental(Context ctx, SourceFile[] sourceFiles)
    {
        var allDiags = collectCheckerDiagnosticsFromFiles(ctx, sourceFiles, (ctx, c, file) =>
            getBindAndCheckDiagnosticsWithChecker(ctx, c, file, true /*includeDeferredGlobals*/));
        var result = new Dictionary<SourceFile, Diagnostic[]>(sourceFiles.Length, ReferenceEqualityComparer.Instance);
        for (int i = 0; i < allDiags.Length; i++)
        {
            result[sourceFiles[i]] = CompilerUtil.filterAndSortDiagnostics(allDiags[i]);
        }
        return result;
    }

    public Diagnostic[] GetSuggestionDiagnostics(Context ctx, SourceFile sourceFile) =>
        collectCheckerDiagnostics(ctx, sourceFile, getSuggestionDiagnosticsWithChecker);

    public Diagnostic[] GetProgramDiagnostics()
    {
        var all = new List<Diagnostic>();
        if (programDiagnostics != null) all.AddRange(programDiagnostics);
        if (contentMapperDiagnostics != null) all.AddRange(contentMapperDiagnostics);
        if (contentMapperOptionDiagnostics != null) all.AddRange(contentMapperOptionDiagnostics);
        all.AddRange(includeProcessor.getDiagnostics(this).GetGlobalDiagnostics() ?? []);
        return CompilerUtil.SortAndDeduplicateDiagnostics(all.ToArray());
    }

    public Diagnostic[] GetOptionsDiagnostics()
    {
        var configFiles = new Dictionary<PathKey, SourceFile>();
        void addConfig(ParsedCommandLine config)
        {
            if (config != null && config.ConfigFile != null)
            {
                configFiles[config.ConfigFile.SourceFile.PathKey()] = config.ConfigFile.SourceFile;
            }
        }
        addConfig(CommandLine());
        RangeResolvedProjectReference((_, config, _, _) =>
        {
            addConfig(config);
            return true;
        });
        var result = new List<Diagnostic>();
        foreach (var d in GetProgramDiagnostics())
        {
            if (d.File() == null || configFiles.ContainsKey(d.File().PathKey()))
            {
                result.Add(d);
            }
        }
        foreach (var file in configFiles.Values)
        {
            result.AddRange(includeProcessor.getDiagnostics(this).GetDiagnosticsForFile(file) ?? []);
        }
        return CompilerUtil.SortAndDeduplicateDiagnostics(result.ToArray());
    }

    internal void collectContentMapperOptionDiagnostics()
    {
        var project = ContentMapperProject();
        if (project == null)
        {
            return;
        }
        var optionDiagnostics = project.Diagnostics() ?? [];
        contentMapperOptionDiagnostics = new List<Diagnostic>(optionDiagnostics.Length);
        foreach (var diagnostic in optionDiagnostics)
        {
            var config = opts.Config;
            if (projectReferenceFileMapper.useSourceOfProjectReference)
            {
                // Referenced mappers cannot report diagnostics unless their sources were parsed, which does not happen when redirected to declaration outputs.
                RangeResolvedProjectReference((_, @ref, _, _) =>
                {
                    if (@ref != null && Array.IndexOf(@ref.ContentMappers() ?? [], diagnostic.Mapper) >= 0)
                    {
                        config = @ref;
                        return false;
                    }
                    return true;
                });
            }
            var (file, loc) = TsOptionsUtil.GetContentMapperOptionDiagnosticLocation(config, diagnostic.Mapper, diagnostic.Path);
            contentMapperOptionDiagnostics.Add(AstUtil.NewExternalDiagnostic(file, loc, diagnostic.Source, Category.Error, diagnostic.Code, diagnostic.MessageText));
        }
    }

    public Diagnostic[] GetIncludeProcessorDiagnostics(SourceFile sourceFile)
    {
        if (SkipTypeChecking(sourceFile, false))
        {
            return null;
        }
        var (filtered, _) = getDiagnosticsWithPrecedingDirectives(sourceFile, includeProcessor.getDiagnostics(this).GetDiagnosticsForFile(sourceFile));
        return filtered;
    }

    public bool SkipTypeChecking(SourceFile sourceFile, bool ignoreNoCheck) =>
        (!ignoreNoCheck && Options().NoCheck.IsTrue()) ||
        Options().SkipLibCheck.IsTrue() && sourceFile.IsDeclarationFile ||
        Options().SkipDefaultLibCheck.IsTrue() && IsSourceFileDefaultLibrary(sourceFile.PathKey()) ||
        IsSourceFromProjectReference(sourceFile.PathKey()) ||
        !canIncludeBindAndCheckDiagnostics(sourceFile);

    internal bool canIncludeBindAndCheckDiagnostics(SourceFile sourceFile)
    {
        if (sourceFile.CheckJsDirective != null && !sourceFile.CheckJsDirective.Value.Enabled)
        {
            return false;
        }

        if (sourceFile.ScriptKind == ScriptKind.TS || sourceFile.ScriptKind == ScriptKind.TSX)
        {
            return true;
        }

        bool isJS = sourceFile.ScriptKind == ScriptKind.JS || sourceFile.ScriptKind == ScriptKind.JSX;
        bool isCheckJS = isJS && AstUtil.IsCheckJSEnabledForFile(sourceFile, Options());
        bool isPlainJS = AstUtil.IsPlainJSFile(sourceFile, Options().CheckJs);

        // By default, only type-check .ts, .tsx, plain JS, and checked JS
        // - plain JS: .js files with no // ts-check and checkJs: undefined
        // - check JS: .js files with either // ts-check or checkJs: true
        return isPlainJS || isCheckJS;
    }

    internal SourceFile[] getSourceFilesToEmit(SourceFile[] targetSourceFiles, bool forceDtsEmit, bool forceJsEmit)
    {
        if (targetSourceFiles == null && !forceDtsEmit && !forceJsEmit)
        {
            lock (sourceFilesToEmitOnce)
            {
                if (!sourceFilesToEmitDone)
                {
                    sourceFilesToEmit = CompilerUtil.getSourceFilesToEmit(this, null, false, false);
                    sourceFilesToEmitDone = true;
                }
            }
            return sourceFilesToEmit;
        }
        return CompilerUtil.getSourceFilesToEmit(this, targetSourceFiles, forceDtsEmit, forceJsEmit);
    }
}

public static partial class CompilerUtil
{
    /// <summary>
    /// Go: <c>compiler.NewProgram</c> — stops loading new source files when ctx is cancelled. An in-progress file read,
    /// parse, or module resolution must finish first.
    /// </summary>
    public static (Program program, Exception err) NewProgram(Context ctx, ProgramOptions opts)
    {
        if (ctx.Err() is { } err0)
        {
            return (null, err0);
        }
        var p = new Program
        {
            opts = opts.ProgramConfig,
            hosts = opts.ProgramHosts,
            caseSensitivity = opts.Host.FS().CaseSensitivity(),
        };
        Action traceDone = opts.Tracing?.Push(Phase.Program, "createProgram", new Dictionary<string, object> { ["configFilePath"] = opts.Config.CompilerOptions().ConfigFilePath }, true);
        try
        {
            (p.processedFiles, p.resolutionData, p.moduleResolutionError) = processAllProgramFiles(ctx, opts, p.SingleThreaded());
            if (ctx.Err() is { } err1)
            {
                return (null, err1);
            }
            p.initCheckerPool(opts.CreateCheckerPool, opts.AssignCheckers);
            p.verifyCompilerOptions();
            p.collectContentMapperOptionDiagnostics();
            if (ctx.Err() is { } err2)
            {
                return (null, err2);
            }
            return (p, null);
        }
        finally
        {
            traceDone?.Invoke();
        }
    }

    internal static bool equalModuleSpecifiers(Node n1, Node n2) =>
        n1.Kind == n2.Kind && (!AstUtil.IsStringLiteral(n1) || n1.Text() == n2.Text());

    internal static bool equalModuleAugmentationNames(Node n1, Node n2) => n1.Kind == n2.Kind && n1.Text() == n2.Text();

    internal static bool equalFileReferences(FileReference f1, FileReference f2) =>
        f1.FileName == f2.FileName && f1.ResolutionMode == f2.ResolutionMode && f1.Preserve == f2.Preserve;

    internal static bool equalCheckJSDirectives(CheckJsDirective? d1, CheckJsDirective? d2) =>
        d1 == null && d2 == null || d1 != null && d2 != null && d1.Value.Enabled == d2.Value.Enabled;

    /// <summary>Go: <c>==</c> on <c>ast.SourceFileParseOptions</c> (a comparable struct).</summary>
    internal static bool equalParseOptions(SourceFileParseOptions a, SourceFileParseOptions b) =>
        a.FileName == b.FileName && a.PathKey == b.PathKey &&
        a.ExternalModuleIndicatorOptions.JSX == b.ExternalModuleIndicatorOptions.JSX &&
        a.ExternalModuleIndicatorOptions.Force == b.ExternalModuleIndicatorOptions.Force;

    /// <summary>Go: <c>slices.EqualFunc</c> (nil and empty are equal).</summary>
    internal static bool equalFunc<T>(T[] a, T[] b, Func<T, T, bool> eq)
    {
        int la = a?.Length ?? 0, lb = b?.Length ?? 0;
        if (la != lb)
        {
            return false;
        }
        for (int i = 0; i < la; i++)
        {
            if (!eq(a[i], b[i]))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Go: <c>slices.Concat</c> over per-file results.</summary>
    internal static Diagnostic[] concat(Diagnostic[][] groups)
    {
        int n = 0;
        foreach (var g in groups)
        {
            n += g?.Length ?? 0;
        }
        var result = new Diagnostic[n];
        int i = 0;
        foreach (var g in groups)
        {
            if (g == null) continue;
            g.CopyTo(result, i);
            i += g.Length;
        }
        return result;
    }

    internal static Diagnostic[] filterAndSortDiagnostics(Diagnostic[] diags)
    {
        var filtered = new List<Diagnostic>(diags?.Length ?? 0);
        foreach (var diag in diags ?? [])
        {
            var file = diag.File();
            if (!diag.ReportsUnnecessary() || file == null || file.SpanMap() == null || diag.Source() != "")
            {
                filtered.Add(diag);
                continue;
            }
            var (_, fidelity) = TsSharp.SpanMapping.SpanMapVirtualExtensions.VirtualToOriginalSpan(file.SpanMap(), diag.Loc());
            if (fidelity != TsSharp.SpanMapping.Fidelity.None)
            {
                filtered.Add(diag);
            }
        }
        return SortAndDeduplicateDiagnostics(filtered.ToArray());
    }

    /// <summary>
    /// Go: <c>compiler.getAdditionalJSSyntacticDiagnostics</c> — option-dependent syntactic diagnostics for JS files
    /// that aren't covered by the parser or the checker. Checks that depend on compiler options can't live in the
    /// parser; the checker handles these for checked files, but doesn't run on unchecked JS files (no checkJs/ts-check).
    /// </summary>
    internal static List<Diagnostic> getAdditionalJSSyntacticDiagnostics(SourceFile file, CompilerOptions options)
    {
        if (options.ExperimentalDecorators.IsTrue())
        {
            return null;
        }
        List<Diagnostic> diags = null;
        // Parameter decorators are only valid with experimentalDecorators. Without it,
        // the checker would report this, but the checker doesn't run on unchecked JS files.
        Visitor walk = null;
        walk = node =>
        {
            if ((node.SubtreeFacts() & SubtreeFacts.SubtreeContainsDecorators) == 0)
            {
                return false;
            }
            if (node.Kind == Kind.Parameter && AstUtil.HasDecorators(node))
            {
                Node decorator = null;
                foreach (var m in node.ModifierNodes() ?? [])
                {
                    if (AstUtil.IsDecorator(m))
                    {
                        decorator = m;
                        break;
                    }
                }
                if (decorator != null)
                {
                    (diags ??= []).Add(AstUtil.NewDiagnostic(file, decorator.Loc, Diagnostics.Decorators_are_not_valid_here));
                }
            }
            node.ForEachChild(walk);
            return false;
        };
        file.AsNode().ForEachChild(walk);
        return diags;
    }
}
