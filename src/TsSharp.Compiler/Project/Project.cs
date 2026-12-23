// Ported from TypeScript v7.1.2: tsc/internal/project/project.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.Module;
using TsSharp.Projects.Ata;
using TsSharp.Projects.Logging;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Diagnostic = TsSharp.Ast.Diagnostic;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.Projects;

public enum ProjectKind
{
    Inferred,
    Configured,

    /// <summary>Made by a client of the API.</summary>
    Synthetic,
}

public enum ProgramUpdateKind
{
    None,

    /// <summary>One file is new; everything else is shared with the old program.</summary>
    Cloned,
    SameFileNames,
    NewFiles,
}

internal readonly record struct CreateProgramResult(Program Program, ProgramUpdateKind UpdateKind);

/// <summary>
/// Project represents a TypeScript project. Only the builder of a snapshot changes it, and then a copy of it.
/// If changing fields, also update the Clone method.
/// </summary>
public sealed class Project : LanguageServices.Project, Dirty.Cloneable<Project>
{
    internal const string hr = "-----------------------------------------------";

    private static ulong s_nextProjectHandle;

    /// <summary>For projects without a config file.</summary>
    private static readonly TypeAcquisition s_defaultTypeAcquisition = new() { Enable = Tristate.TSTrue, DisableFilenameBasedTypeAcquisition = Tristate.TSFalse };

    public readonly ProjectKind Kind;
    private readonly ID id;
    private readonly Handle handle;
    internal readonly RootedDirectoryPath projectDirectory;
    private readonly RootedFilePath configFileName;
    internal readonly PathKey configFilePath;

    internal bool dirty;

    /// <summary>The only file that changed since the program was made. Empty if that is not known, or not the case.</summary>
    internal PathKey dirtyFilePath;

    internal ProjectCompilerHost? host;
    private ParsedCommandLine? commandLine;
    private ParsedCommandLine? commandLineWithTypingsFiles;
    public Program? Program { get; internal set; }

    /// <summary>The kind of update that was performed on the program last time it was updated.</summary>
    public ProgramUpdateKind ProgramUpdateKind { get; internal set; }

    /// <summary>The ID of the snapshot that created the program stored in this project.</summary>
    public ulong ProgramLastUpdate { get; internal set; }

    /// <summary>
    /// Set of projects that this project could be referencing.
    /// Only set before actually loading config file to get actual project references
    /// </summary>
    internal Set<PathKey>? potentialProjectReferences;

    internal WatchedFiles<SyncMap<PathKey, RootedFilePath>> programFilesWatch;

    /// <summary>Null if no typings are installed.</summary>
    internal WatchedFiles<PatternsAndIgnored>? typingsWatch;
    internal WatchedFiles<RootedFilePath[]> contentMapperWatch;
    internal Set<PathKey>? contentMapperWatchedFiles;

    internal ProjectCheckerPool? checkerPool;

    internal ModuleResolverFactory? moduleResolverFactory;
    internal ulong moduleResolverID;

    /// <summary>
    /// installedTypingsInfo is the value of `project.ComputeTypingsInfo()` that was
    /// used during the most recently completed typings installation.
    /// </summary>
    internal TypingsInfo? installedTypingsInfo;

    /// <summary>typingsFiles are the root files added by the typings installer.</summary>
    internal RootedFilePath[] typingsFiles = [];

    private Project(
        ID id, ProjectKind kind, RootedDirectoryPath projectDirectory, RootedFilePath configFileName, PathKey configFilePath,
        ProjectCollectionBuilder builder, LogTree? logger)
    {
        logger?.Log($"Creating {kind}Project: {id}, currentDirectory: {projectDirectory}");
        Kind = kind;
        this.id = id;
        handle = new Handle(Interlocked.Increment(ref s_nextProjectHandle));
        this.projectDirectory = projectDirectory;
        this.configFileName = configFileName;
        this.configFilePath = configFilePath;
        dirty = true;

        const WatchKind all = WatchKind.Create | WatchKind.Change | WatchKind.Delete;
        bool relativePatternSupport = builder.relativePatternSupport;
        CaseSensitivity caseSensitivity = builder.fs.fs.CaseSensitivity();
        programFilesWatch = new WatchedFiles<SyncMap<PathKey, RootedFilePath>>(
            "program files for " + id, all, relativePatternSupport,
            WatchUtil.CreateResolutionLookupGlobMapper(builder.sessionOptions.CurrentDirectory, builder.sessionOptions.DefaultLibraryPath, projectDirectory, caseSensitivity));
        if (!builder.sessionOptions.TypingsLocation.IsEmpty)
        {
            typingsWatch = new WatchedFiles<PatternsAndIgnored>("typings installer files", all, relativePatternSupport, WatchUtil.Identity);
        }
        contentMapperWatch = WatchUtil.NewWatchedFilesForPaths(
            "content mapper configuration files for " + id, all, relativePatternSupport, builder.sessionOptions.CurrentDirectory, caseSensitivity);
    }

    /// <summary>For Clone.</summary>
    private Project(Project p)
    {
        Kind = p.Kind;
        id = p.id;
        handle = p.handle;
        projectDirectory = p.projectDirectory;
        configFileName = p.configFileName;
        configFilePath = p.configFilePath;

        dirty = p.dirty;
        dirtyFilePath = p.dirtyFilePath;

        host = p.host;
        commandLine = p.commandLine;
        commandLineWithTypingsFiles = p.commandLineWithTypingsFiles;
        Program = p.Program;
        ProgramUpdateKind = ProgramUpdateKind.None;
        ProgramLastUpdate = p.ProgramLastUpdate;
        potentialProjectReferences = p.potentialProjectReferences;

        programFilesWatch = p.programFilesWatch;
        typingsWatch = p.typingsWatch;
        contentMapperWatch = p.contentMapperWatch;
        contentMapperWatchedFiles = p.contentMapperWatchedFiles;

        checkerPool = p.checkerPool;
        moduleResolverFactory = p.moduleResolverFactory;
        moduleResolverID = p.moduleResolverID;

        installedTypingsInfo = p.installedTypingsInfo;
        typingsFiles = p.typingsFiles;
    }

    internal static Project NewConfiguredProject(RootedFilePath configFileName, PathKey configFilePath, ProjectCollectionBuilder builder, LogTree? logger) =>
        new(ConfiguredProjectID.FromPathKey(configFilePath).AsID(), ProjectKind.Configured, configFileName.Directory(), configFileName, configFilePath, builder, logger);

    /// <param name="compilerOptions">Null for the default.</param>
    internal static Project NewInferredProject(
        RootedDirectoryPath projectDirectory, CompilerOptions? compilerOptions, RootedFilePath[] rootFileNames, ProjectReference[]? projectReferences,
        Mapper[]? contentMappers, ProjectCollectionBuilder builder, LogTree? logger)
    {
        var p = new Project(Projects.ID.InferredProject, ProjectKind.Inferred, projectDirectory, default, default, builder, logger);
        compilerOptions ??= new CompilerOptions
        {
            AllowJs = Tristate.TSTrue,
            Module = ModuleKind.ESNext,
            ModuleResolution = ModuleResolutionKind.Bundler,
            Target = ScriptTarget.LatestStandard,
            Jsx = JsxEmit.ReactJSX,
            AllowImportingTsExtensions = Tristate.TSTrue,
            StrictNullChecks = Tristate.TSTrue,
            StrictFunctionTypes = Tristate.TSTrue,
            SourceMap = Tristate.TSTrue,
            AllowNonTsExtensions = Tristate.TSTrue,
            ResolveJsonModule = Tristate.TSTrue,
        };
        p.commandLine = NewInferredProjectCommandLine(compilerOptions, rootFileNames, projectReferences, contentMappers, projectDirectory, builder.fs.fs.CaseSensitivity());
        return p;
    }

    internal static Project NewSyntheticProject(
        SyntheticProjectID id, RootedDirectoryPath projectDirectory, CompilerOptions compilerOptions, RootedFilePath[] rootFileNames,
        ProjectReference[]? projectReferences, Mapper[]? contentMappers, ProjectCollectionBuilder builder, LogTree? logger) =>
        new(id.AsID(), ProjectKind.Synthetic, projectDirectory, default, default, builder, logger)
        {
            commandLine = NewInferredProjectCommandLine(compilerOptions, rootFileNames, projectReferences, contentMappers, projectDirectory, builder.fs.fs.CaseSensitivity()),
        };

    internal static ParsedCommandLine NewInferredProjectCommandLine(
        CompilerOptions compilerOptions, RootedFilePath[] rootFileNames, ProjectReference[]? projectReferences, Mapper[]? contentMappers,
        RootedDirectoryPath projectDirectory, CaseSensitivity caseSensitivity)
    {
        ParsedCommandLine commandLine = TsOptionsUtil.NewParsedCommandLine(compilerOptions, rootFileNames, projectReferences, projectDirectory, caseSensitivity);
        commandLine.ParsedConfig.ContentMappers = contentMappers;
        return commandLine;
    }

    /// <summary>Null before the config file of a configured project is read.</summary>
    public ParsedCommandLine? CommandLine => commandLine;

    public RootedDirectoryPath CurrentDirectory() => projectDirectory;

    /// <summary>
    /// DisplayName returns a short, human-readable name for the project,
    /// relative to the given workspace root directory.
    /// For configured projects, this is the config file path made relative.
    /// For inferred projects, this is the last component of the project directory.
    /// </summary>
    public string DisplayName(RootedDirectoryPath cwd)
    {
        if (Kind == ProjectKind.Inferred) return projectDirectory.BaseName();
        RootedFilePath name = Kind == ProjectKind.Configured ? ConfigFileName() : TsPathUtil.RootedFilePathFromNormalized(id.String());
        return CaseSensitivity.CaseInsensitive.RelativePathFromDirectory(cwd, name) is (var relativePath, true) ? relativePath.AsString() : name.AsString();
    }

    public ID ID() => id;

    public Handle Handle() => handle;

    /// <summary>ConfigFileName panics if Kind is not Configured.</summary>
    public RootedFilePath ConfigFileName() =>
        Kind == ProjectKind.Configured ? configFileName : throw new InvalidOperationException("ConfigFileName called on non-configured project");

    /// <summary>ConfigFilePath panics if Kind is not Configured.</summary>
    public PathKey ConfigFilePath() =>
        Kind == ProjectKind.Configured ? configFilePath : throw new InvalidOperationException("ConfigFilePath called on non-configured project");

    public string Id() => id.String();

    public Program GetProgram() => Program!;

    public bool IsDirty() => dirty;

    /// <summary>
    /// GetProjectDiagnostics returns program diagnostics combined with any global
    /// diagnostics discovered during checking. These are the diagnostics reported on
    /// the tsconfig.json file.
    /// </summary>
    public Diagnostic[] GetProjectDiagnostics() => CompilerUtil.SortAndDeduplicateDiagnostics(
        [.. Program!.GetConfigFileParsingDiagnostics(), .. Program.GetProgramDiagnostics(), .. checkerPool?.GetGlobalDiagnostics() ?? []]);

    public bool HasFile(RootedFilePath fileName) => ContainsFile(host!.FS().CaseSensitivity().PathKey(fileName.AsPath()));

    internal bool ContainsFile(PathKey path) => Program?.GetSourceFileByPath(path) is not null;

    public bool IsSourceFromProjectReference(PathKey path) => Program is not null && Program.IsSourceFromProjectReference(path);

    public Project Clone() => new(this);

    /// <summary>
    /// SetCommandLine reassigns the project's command line and resets all state derived
    /// from it. Changing the command line always requires a full program rebuild, so the
    /// project is marked fully dirty. It also resets:
    ///   - the memoized command line augmented with typings files (so
    ///     the augmented command line is rebuilt from the new command line on next access);
    ///   - potentialProjectReferences, the pre-load placeholder derived from the old
    ///     command line (always nil for inferred projects, which have no project references).
    /// </summary>
    internal void SetCommandLine(ParsedCommandLine commandLine)
    {
        this.commandLine = commandLine;
        commandLineWithTypingsFiles = null;
        potentialProjectReferences = null;
        dirty = true;
        dirtyFilePath = default;
    }

    /// <summary>The files that type acquisition found or installed become roots of the program.</summary>
    internal void SetTypingsFiles(RootedFilePath[] files)
    {
        typingsFiles = files;
        dirty = true;
        dirtyFilePath = default;
        commandLineWithTypingsFiles = null;
    }

    /// <summary>returns the command line augmented with typing files if ATA is enabled. The same object for the same files.</summary>
    internal ParsedCommandLine GetCommandLineWithTypingsFiles()
    {
        if (typingsFiles.Length == 0 || GetTypeAcquisition()?.Enable.IsTrue() != true) return commandLine!;
        if (Volatile.Read(ref commandLineWithTypingsFiles) is { } cached) return cached;
        ParsedCommandLine augmented = commandLine!.WithFileNames([.. commandLine.FileNames(), .. typingsFiles]);
        return Interlocked.CompareExchange(ref commandLineWithTypingsFiles, augmented, null) ?? augmented;
    }

    internal void SetPotentialProjectReference(PathKey configFilePath)
    {
        potentialProjectReferences = potentialProjectReferences is null ? new Set<PathKey>() : potentialProjectReferences.Clone();
        potentialProjectReferences!.Add(configFilePath);
    }

    internal bool HasPotentialProjectReference(ProjectTreeRequest projectTreeRequest, CaseSensitivity caseSensitivity)
    {
        if (commandLine is not null)
        {
            foreach (RootedFilePath path in commandLine.ResolvedProjectReferencePaths() ?? [])
            {
                if (projectTreeRequest.IsProjectReferenced(caseSensitivity.PathKey(path.AsPath()))) return true;
            }
        }
        else if (potentialProjectReferences is not null)
        {
            foreach (PathKey path in potentialProjectReferences.Keys()!)
            {
                if (projectTreeRequest.IsProjectReferenced(path)) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Makes the program, and binds its files: features read symbols without a checker.
    /// The program owns its files in the parse caches from here on, so this cannot be canceled.
    /// </summary>
    internal CreateProgramResult CreateProgram(Context ctx)
    {
        Context programCtx = Context.WithCancellation(ctx, CancellationToken.None);
        ProjectCompilerHost host = this.host!;
        ProjectCollectionBuilder builder = host.builder!;
        var updateKind = ProgramUpdateKind.NewFiles;
        bool programCloned = false;
        Program newProgram;
        Exception? err;
        CheckerPool createCheckerPool(Program program) => new ProjectCheckerPool(host.sessionOptions.CheckerPoolOptions, program);
        Action? cleanupModuleResolver = null;
        IResolver createModuleResolver(ResolverOptions options)
        {
            if (moduleResolverFactory is null) return ModuleUtil.NewResolver(options);
            (IResolver resolver, cleanupModuleResolver) = moduleResolverFactory.NewResolver(ctx, options);
            return resolver;
        }

        try
        {
            // Create the command line, potentially augmented with typing files
            ParsedCommandLine commandLine = GetCommandLineWithTypingsFiles();
            if (!dirtyFilePath.IsEmpty && Program is not null && Program.CommandLine() == commandLine)
            {
                (newProgram, SourceFile? dirtyFile, programCloned, err) = Program.UpdateProgram(programCtx, dirtyFilePath, host, createCheckerPool, createModuleResolver);
                if (programCloned)
                {
                    updateKind = ProgramUpdateKind.Cloned;
                    foreach (SourceFile file in newProgram.SourceFiles())
                    {
                        // Use pointer identity: dirtyFile is the exact instance UpdateProgram acquired,
                        // and it is the only file whose refcount is already accounted for.
                        // UpdateProgram acquired the changed file only, so we need to ref everything else
                        if (file != dirtyFile) builder.programFiles.Ref(file);
                    }
                    foreach (DuplicateSourceFile file in newProgram.DuplicateSourceFiles() ?? []) builder.programFiles.Ref(file);
                }
                else if (dirtyFile is not null)
                {
                    // UpdateProgram always acquires the dirty file before deciding whether it can
                    // reuse the old program. If it falls back to a full rebuild, release that
                    // speculative acquire so the rebuilt program is the only remaining owner.
                    builder.programFiles.Deref(dirtyFile);
                }
            }
            else
            {
                (newProgram, err) = CompilerUtil.NewProgram(programCtx, new ProgramOptions
                {
                    Host = host,
                    Config = commandLine,
                    UseSourceOfProjectReference = true,
                    TypingsLocation = GetTypeAcquisition()?.Enable.IsTrue() == true ? host.sessionOptions.TypingsLocation : default,
                    CreateCheckerPool = createCheckerPool,
                    CreateModuleResolver = createModuleResolver,
                });
            }
        }
        finally
        {
            cleanupModuleResolver?.Invoke();
        }

        if (err is not null) throw new InvalidOperationException("cannot create the program: " + err.Message, err);
        if (!programCloned && Program is not null && Program.HasSameFileNames(newProgram)) updateKind = ProgramUpdateKind.SameFileNames;

        newProgram.BindSourceFiles();
        return new CreateProgramResult(newProgram, updateKind);
    }

    internal WatchedFiles<SyncMap<PathKey, RootedFilePath>> CloneWatchers() => programFilesWatch.Clone(host!.sourceFS.seenFiles!);

    internal void Print(bool writeFileNames, StringBuilder builder)
    {
        builder.Append($"\nProject '{id}'\n");
        if (Program is null)
        {
            builder.Append("\tFiles (0) NoProgram\n");
        }
        else
        {
            SourceFile[] sourceFiles = Program.GetSourceFiles();
            builder.Append($"\tFiles ({sourceFiles.Length})\n");
            if (writeFileNames)
            {
                foreach (SourceFile sourceFile in sourceFiles) builder.Append("\t\t").Append(sourceFile.FileName().AsString()).Append('\n');
            }
        }
        builder.Append(hr);
    }

    /// <summary>GetTypeAcquisition returns the type acquisition settings for this project.</summary>
    public TypeAcquisition? GetTypeAcquisition() => Kind == ProjectKind.Configured ? commandLine?.TypeAcquisition() : s_defaultTypeAcquisition;

    /// <summary>GetUnresolvedImports extracts unresolved imports from this project's program.</summary>
    public Set<string>? GetUnresolvedImports() => Program?.GetUnresolvedImports();

    /// <summary>ShouldTriggerATA determines if ATA should be triggered for this project.</summary>
    internal bool ShouldTriggerATA(ulong snapshotID)
    {
        if (Program is null || commandLine is null || GetTypeAcquisition()?.Enable.IsTrue() != true) return false;
        if (installedTypingsInfo is null || ProgramLastUpdate == snapshotID && ProgramUpdateKind == ProgramUpdateKind.NewFiles) return true;
        return !installedTypingsInfo.Equals(ComputeTypingsInfo());
    }

    internal TypingsInfo ComputeTypingsInfo() => new()
    {
        CompilerOptions = commandLine!.CompilerOptions(),
        TypeAcquisition = GetTypeAcquisition(),
        UnresolvedImports = GetUnresolvedImports(),
    };
}
