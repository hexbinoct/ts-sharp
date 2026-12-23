// Ported from TypeScript v7.1.2: tsc/internal/project/snapshot.go (what a new snapshot is asked for)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Module;
using TsSharp.Projects.Ata;
using TsSharp.Projects.Logging;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.Projects;

public interface ModuleResolverFactory
{
    /// <returns>The resolver, and what to call when the program is made.</returns>
    (IResolver resolver, Action cleanup) NewResolver(Context ctx, ResolverOptions options);
}

public class APICreateProgramRequest
{
    public RootedFilePath[] RootFileNames { get; init; } = [];

    /// <summary>May be null only for a program that exists: then its options stay.</summary>
    public CompilerOptions? CompilerOptions { get; init; }
    public ProjectReference[]? ProjectReferences { get; init; }
    public Diagnostic[]? ConfigFileParsingDiagnostics { get; init; }
    public ModuleResolverFactory? ModuleResolverFactory { get; init; }
    public ulong ModuleResolverID { get; init; }
}

public sealed class APIReconfigureProgramRequest : APICreateProgramRequest
{
    public SyntheticProjectID ProgramID { get; init; }
}

public sealed class APISnapshotRequest
{
    public UserPreferences? UserPreferences { get; init; }
    public DocumentUri PrepareAutoImports { get; init; }
    public Set<RootedFilePath>? OpenProjects { get; init; }
    public Set<PathKey>? CloseProjects { get; init; }
    public Dictionary<PathKey, RootedFilePath>? OpenFiles { get; init; }
    public Set<PathKey>? CloseFiles { get; init; }
    public APICreateProgramRequest[]? CreatePrograms { get; init; }
    public APIReconfigureProgramRequest[]? ReconfigurePrograms { get; init; }
    public Set<SyntheticProjectID>? RemovePrograms { get; init; }
    public Set<ID>? EnsurePrograms { get; init; }
    public bool EnsureAllPrograms { get; init; }
    public Dictionary<PathKey, RootedFilePath>? EnsureFiles { get; init; }
    public IFS? FileSystem { get; init; }

    /// <summary>
    /// ReplaceFileSystem indicates a total filesystem replacement. Layers use
    /// per-path file changes instead of invalidating all inherited state.
    /// </summary>
    public bool ReplaceFileSystem { get; init; }
}

/// <param name="referencedProjects">If null, all project trees need to be loaded, otherwise only those that are referenced</param>
public sealed class ProjectTreeRequest(IReadOnlySet<PathKey>? referencedProjects = null)
{
    public bool IsAllProjects() => referencedProjects is null;

    public bool IsProjectReferenced(PathKey projectID) => referencedProjects is not null && referencedProjects.Contains(projectID);

    public IEnumerable<PathKey> Projects() => referencedProjects ?? (IEnumerable<PathKey>)[];
}

/// <summary>What must be loaded and up to date in a snapshot.</summary>
public class ResourceRequest
{
    /// <summary>
    /// Documents are URIs that were requested by the client.
    /// The new snapshot should ensure projects for these URIs have loaded programs.
    /// </summary>
    public DocumentUri[] Documents { get; init; } = [];

    /// <summary>
    /// ConfiguredProjectDocuments are URIs for which configured projects should be loaded
    /// (if disableSolutionSearching/disableReferencedProjectLoad settings allow),
    /// but no inferred project should be created if no configured project is found.
    /// This is used by cross-project operations like find-all-references.
    /// </summary>
    public DocumentUri[] ConfiguredProjectDocuments { get; init; } = [];

    /// <summary>
    /// Update requested Projects.
    /// this is used when we want to get LS and from all the Projects the file can be part of
    /// </summary>
    public ID[] Projects { get; init; } = [];

    /// <summary>
    /// Update and ensure project trees that reference the projects
    /// This is used to compute the solution and project tree so that
    /// we can find references across all the projects in the solution irrespective of which project is open
    /// </summary>
    public ProjectTreeRequest? ProjectTree { get; init; }

    /// <summary>AutoImports is the document URI for which auto imports should be prepared.</summary>
    public DocumentUri AutoImports { get; init; }
}

/// <summary>What is different in a new snapshot.</summary>
internal sealed class SnapshotChange
{
    internal ResourceRequest Request { get; init; } = new();
    internal UpdateReason Reason { get; init; }

    /// <summary>
    /// fs overrides the session filesystem for this snapshot. It is used by API
    /// snapshots that supply their own memory or cache filesystem.
    /// </summary>
    internal IFS? FS { get; init; }
    internal bool FileSystemOverride { get; init; }
    internal bool ReplaceFileSystem { get; init; }

    /// <summary>fileChanges are the changes that have occurred since the last snapshot.</summary>
    internal FileChangeSummary FileChanges { get; init; }

    /// <summary>
    /// compilerOptionsForInferredProjects is the compiler options to use for inferred projects.
    /// It should only be set the value in the next snapshot should be changed. If null, the
    /// value from the previous snapshot will be copied to the new snapshot.
    /// </summary>
    internal CompilerOptions? CompilerOptionsForInferredProjects { get; init; }
    internal ContentMapperContributions? ContentMapperContributions { get; init; }
    internal UserPreferences? NewConfig { get; init; }

    /// <summary>ataChanges contains ATA-related changes to apply to projects in the new snapshot.</summary>
    internal Dictionary<ID, ATAStateChange>? AtaChanges { get; init; }
    internal APISnapshotRequest? ApiRequest { get; init; }

    /// <summary>cleanFileCache triggers cleaning of cached files not referenced by any open project.</summary>
    internal bool CleanFileCache { get; init; }
}

/// <summary>ATAStateChange represents a change to a project's ATA state.</summary>
/// <param name="TypingsInfo">TypingsInfo is the new typings info for the project.</param>
/// <param name="TypingsFiles">TypingsFiles is the new list of typing files for the project.</param>
/// <param name="TypingsFilesToWatch">TypingsFilesToWatch is the new list of typing files to watch for changes.</param>
internal sealed record ATAStateChange(TypingsInfo TypingsInfo, RootedFilePath[] TypingsFiles, RootedPath[] TypingsFilesToWatch, LogTree? Logs);
