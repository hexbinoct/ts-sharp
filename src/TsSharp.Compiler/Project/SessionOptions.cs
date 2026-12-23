// Ported from TypeScript v7.1.2: tsc/internal/project/session.go (the options)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects.Ata;
using TsSharp.TsPath;
using TsSharp.Vfs;
using WorkspaceFolder = TsSharp.LanguageServices.WorkspaceFolder;

namespace TsSharp.Projects;

public enum UpdateReason
{
    Unknown,
    DidOpenFile,
    DidCloseFile,
    DidChangeCompilerOptionsForInferredProjects,
    RequestedLanguageServicePendingChanges,
    RequestedLanguageServiceProjectNotLoaded,
    RequestedLanguageServiceForFileNotOpen,
    RequestedLanguageServiceProjectDirty,
    RequestedLoadProjectTree,
    RequestedLanguageServiceWithAutoImports,

    /// <summary>Unloads unused configured projects and cleans the file cache.</summary>
    IdleCleanDiskCache,
    DidChangeConfigFile,
    DidChangeContentMapperContributions,
}

/// <summary>Content mappers that extensions of the editor bring along, for files without a tsconfig.</summary>
public sealed record ContentMapperContributions(Mapper[] Mappers, string[] Extensions);

/// <summary>
/// SessionOptions are the immutable initialization options for a session.
/// Snapshots may reference them as a pointer since they never change.
/// </summary>
public sealed class SessionOptions
{
    public RootedDirectoryPath CurrentDirectory { get; init; }
    public RootedDirectoryPath DefaultLibraryPath { get; init; }

    /// <summary>Where typings are installed. Empty: none are.</summary>
    public RootedDirectoryPath TypingsLocation { get; init; }
    public PositionEncodingKind PositionEncoding { get; init; }
    public bool WatchEnabled { get; init; }
    public bool LoggingEnabled { get; init; }
    public bool TelemetryEnabled { get; init; }
    public bool PushDiagnosticsEnabled { get; init; }

    /// <summary>
    /// RunExternalCode allows configured content mappers to run their (external) processes,
    /// gated on workspace trust by the client. It corresponds to the --runExternalCode CLI flag.
    /// </summary>
    public bool RunExternalCode { get; init; }
    public RootedDirectoryPath[]? InitialWorkspaceRoots { get; init; }
    public WorkspaceFolder[] InitialWorkspaceFolders { get; init; } = [];
    public TimeSpan DebounceDelay { get; init; }

    /// <summary>
    /// <see cref="Client.RefreshDiagnostics"/> waits for further calls itself, so the session asks at once instead of after
    /// <see cref="DebounceDelay"/>.
    /// </summary>
    public bool ClientDebouncesRefresh { get; init; }
    public CheckerPoolOptions? CheckerPoolOptions { get; init; }
}

public sealed class SessionInit
{
    /// <summary>Has the capabilities of the client. Its end stops all background work.</summary>
    public Context BackgroundCtx { get; set; } = Context.Background;
    public required SessionOptions Options { get; set; }
    public required IFS FS { get; set; }
    public Client? Client { get; set; }
    public Logging.Logger? Logger { get; set; }
    public NpmExecutor? NpmExecutor { get; set; }

    /// <summary>Spawner launches content mapper processes. It is null when the host cannot spawn processes.</summary>
    public Spawner? Spawner { get; set; }
    public ContentMapping.Logger? ContentMapperLogger { get; set; }
    public ParseCache? ParseCache { get; set; }
    public ContentMappedParseCache? ContentMappedParseCache { get; set; }

    /// <summary>
    /// Called when the session has let go of what it does not need, after 30 idle seconds. Go calls <c>runtime.GC()</c>, whose
    /// pauses are short; a collection here that gives memory back stops the whole process, so that is up to the host.
    /// </summary>
    public Action? ReleaseMemory { get; set; }

    /// <summary>For tests.</summary>
    internal TimeProvider Time { get; set; } = TimeProvider.System;
}
