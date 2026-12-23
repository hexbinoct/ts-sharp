// Ported from TypeScript v7.1.2: tsc/internal/api/session.go (snapshots)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.Json;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Diagnostic = TsSharp.Ast.Diagnostic;
using ID = TsSharp.Projects.ID;

namespace TsSharp.Api;

public sealed partial class Session
{
    private object? AnswerSnapshotRequest(Context ctx, string method, JsonValue json) => method switch
    {
        "createSnapshot" => CreateSnapshot(ctx, Read<CreateSnapshotParams>(json)),
        "updateSnapshot" => UpdateSnapshot(ctx, Read<UpdateSnapshotParams>(json)),
        "getCurrentLanguageServerSnapshot" => GetCurrentLanguageServerSnapshot(ctx, Read<GetCurrentLanguageServerSnapshotParams>(json)),
        "release" => Release(Read<ReleaseParams>(json)),
        "getDefaultProjectForFile" => GetDefaultProjectForFile(Read<GetDefaultProjectForFileParams>(json)),
        _ => s_unknown,
    };

    /// <summary>A snapshot with nothing of any other.</summary>
    private CreateSnapshotResponse CreateSnapshot(Context ctx, CreateSnapshotParams changes)
    {
        FileChangeSummary fileChanges = ToFileChangeSummary(changes.FileNotifications);
        RequestedChanges request = ToRequestedChanges(changes, new OpenState());
        IFS? fileSystem = changes.FileSystem is null ? null : CreateRequestFileSystem(changes.FileSystem, FS(), FS(), ref fileChanges);
        Snapshot root = snapshotHost.NewRootSnapshot();
        try
        {
            return MakeSnapshot(ctx, root, null, "create", changes, request, fileSystem, fileChanges);
        }
        finally
        {
            root.Deref();
        }
    }

    private CreateSnapshotResponse UpdateSnapshot(Context ctx, UpdateSnapshotParams @params)
    {
        SnapshotData data = GetSnapshot(@params.Snapshot, retain: true);
        try
        {
            CreateSnapshotParams changes = @params.Changes ?? new CreateSnapshotParams();
            FileChangeSummary fileChanges = ToFileChangeSummary(changes.FileNotifications);
            RequestedChanges request = ToRequestedChanges(changes, data.OpenState);
            IFS? fileSystem = data.FileSystem;
            if (changes.FileSystem is not null)
            {
                fileSystem = CreateRequestFileSystem(changes.FileSystem, fileSystem ?? FS(), data.Snapshot.FS(), ref fileChanges);
            }
            return MakeSnapshot(ctx, data.Snapshot, data.Snapshot, "update", changes, request, fileSystem, fileChanges);
        }
        finally
        {
            ReleaseSnapshot(@params.Snapshot);
        }
    }

    private CreateSnapshotResponse MakeSnapshot(
        Context ctx, Snapshot from, Snapshot? comparedTo, string verb, CreateSnapshotParams changes, RequestedChanges request, IFS? fileSystem, FileChangeSummary fileChanges)
    {
        (Snapshot snapshot, Exception? err) = snapshotHost.CloneSnapshot(ctx, from, fileChanges, request.ToRequest(
            changes.UserPreferences,
            changes.PrepareAutoImports is { } file ? ToURI(file) : default,
            fileSystem,
            replaceFileSystem: fileSystem is not null && changes.FileSystem is { } given && given.ReplacesFileSystem()));
        try
        {
            if (err is not null)
            {
                throw RequestException.Client($"failed to {verb} snapshot", err);
            }
            ThrowIfAutoImportsAreMissing(ctx, snapshot, changes.PrepareAutoImports);
            ThrowIfModuleResolutionFailed(snapshot);
            CreateSnapshotResponse response = Response(snapshot, comparedTo, changes);
            Register(snapshot, request.OpenState, fileSystem);
            return response;
        }
        catch
        {
            snapshot.Deref();
            throw;
        }
    }

    private IFS CreateRequestFileSystem(RequestFileSystem fileSystem, IFS @base, IFS baseContents, ref FileChangeSummary fileChanges)
    {
        if (fileSystem.Kind == RequestFileSystem.KindSnapshot)
        {
            if (fileSystem.Files.Count != 0 || fileSystem.Directories is { Count: not 0 } || fileSystem.Symlinks is { Count: not 0 } || fileSystem.RemovedPaths.Length != 0)
            {
                throw Invalid("snapshot filesystem entries must be supplied in fileSystem");
            }
            if (fileSystem.FileSystem is { Kind: not (RequestFileSystem.KindLayer or RequestFileSystem.KindFull) })
            {
                throw Invalid("only a layer or full filesystem can be applied on top of a snapshot filesystem");
            }
            SnapshotData source;
            try
            {
                source = GetSnapshot(fileSystem.Snapshot, retain: true);
            }
            catch (RequestException e)
            {
                throw RequestException.Client(e.Error);
            }
            try
            {
                @base = RequestFS.Rebase(source.FileSystem, @base, baseContents, ref fileChanges);
            }
            finally
            {
                ReleaseSnapshot(fileSystem.Snapshot);
            }
            if (fileSystem.FileSystem is null)
            {
                return @base;
            }
            fileSystem = fileSystem.FileSystem;
        }
        if (fileSystem.Snapshot != 0 || fileSystem.FileSystem is not null)
        {
            throw Invalid("snapshot and fileSystem are only valid for a snapshot filesystem");
        }
        (IFS? fs, Exception? err) = RequestFS.NewForUpdate(fileSystem, @base, GetCurrentDirectory(), ref fileChanges);
        return err is null ? fs! : throw RequestException.Client(err);

        // Go says it twice.
        static RequestException Invalid(string message) => RequestException.Client(RequestException.Client(message).Error);
    }

    /// <summary>What a client wants of a snapshot, as the project system wants it.</summary>
    private sealed class RequestedChanges
    {
        /// <summary>What the client has open with these changes.</summary>
        public required OpenState OpenState;
        public readonly Set<RootedFilePath> OpenProjects = new();
        public readonly Set<PathKey> CloseProjects = new();
        public readonly Dictionary<PathKey, RootedFilePath> OpenFiles = [];
        public readonly Dictionary<PathKey, RootedFilePath> EnsureFiles = [];
        public readonly Set<PathKey> CloseFiles = new();
        public required APICreateProgramRequest[] CreatePrograms;
        public required APIReconfigureProgramRequest[] ReconfigurePrograms;
        public readonly Set<SyntheticProjectID> RemovePrograms = new();
        public readonly Set<ID> EnsurePrograms = new();
        public bool EnsureAllPrograms;

        public APISnapshotRequest ToRequest(
            LanguageServices.LsUtil.UserPreferences? userPreferences = null, DocumentUri prepareAutoImports = default, IFS? fileSystem = null, bool replaceFileSystem = false) => new()
            {
                UserPreferences = userPreferences,
                PrepareAutoImports = prepareAutoImports,
                OpenProjects = Requested(OpenProjects),
                CloseProjects = Requested(CloseProjects),
                OpenFiles = EnsureFiles.Count == 0 ? null : OpenFiles,
                CloseFiles = Requested(CloseFiles),
                CreatePrograms = CreatePrograms,
                ReconfigurePrograms = ReconfigurePrograms,
                RemovePrograms = Requested(RemovePrograms),
                EnsurePrograms = Requested(EnsurePrograms),
                EnsureAllPrograms = EnsureAllPrograms,
                EnsureFiles = EnsureFiles.Count == 0 ? null : EnsureFiles,
                FileSystem = fileSystem,
                ReplaceFileSystem = replaceFileSystem,
            };

        /// <summary>Null if nothing was asked for, which is not the same as nothing left of it.</summary>
        private static Set<T>? Requested<T>(Set<T> set) where T : notnull => set.M is null ? null : set;
    }

    /// <summary>
    /// Only what is not open in <paramref name="current"/> is opened, and only what is open there is closed: the snapshots
    /// count.
    /// </summary>
    private RequestedChanges ToRequestedChanges(SnapshotRequestChangesParams changes, OpenState current)
    {
        var reconfigured = new HashSet<SyntheticProjectID>();
        var request = new RequestedChanges
        {
            OpenState = new OpenState(current),
            CreatePrograms = [],
            ReconfigurePrograms = [],
        };
        foreach (DocumentIdentifier project in changes.OpenProjects)
        {
            RootedFilePath configFileName = ToFileName(project);
            if (ConfiguredProjectID.Parse(PathKey(configFileName)) is not (var id, true))
            {
                throw RequestException.Client($"invalid configured project ID: {configFileName.AsString()}");
            }
            request.EnsurePrograms.Add(id.AsID());
            request.OpenProjects.Add(configFileName);
        }
        foreach (DocumentIdentifier project in changes.CloseProjects)
        {
            request.CloseProjects.Add(PathKey(ToFileName(project)));
        }
        foreach (DocumentIdentifier file in changes.OpenFiles ?? [])
        {
            RootedFilePath fileName = ToFileName(file);
            if (request.EnsureFiles.TryAdd(PathKey(fileName), fileName))
            {
                request.OpenFiles.Add(PathKey(fileName), fileName);
            }
        }
        foreach (DocumentIdentifier file in changes.CloseFiles)
        {
            request.CloseFiles.Add(ToURI(file).PathKey(caseSensitivity));
        }
        CreateSnapshotProgramParams?[] created = changes.CreatePrograms ?? [];
        request.CreatePrograms = new APICreateProgramRequest[created.Length];
        for (int i = 0; i < created.Length; i++)
        {
            CreateSnapshotProgramParams program = created[i] ?? throw RequestException.Client($"createPrograms[{i}] must not be null");
            ProgramRequest parts = ToProgramRequest(program.RootFiles, program.CompilerOptionsInput, program.Options);
            request.CreatePrograms[i] = new APICreateProgramRequest
            {
                RootFileNames = parts.RootFileNames,
                CompilerOptions = parts.CompilerOptions,
                ProjectReferences = parts.ProjectReferences,
                ConfigFileParsingDiagnostics = parts.Diagnostics,
                ModuleResolverFactory = parts.Factory,
                ModuleResolverID = parts.ModuleResolver,
            };
        }
        request.ReconfigurePrograms = new APIReconfigureProgramRequest[changes.ReconfigurePrograms.Length];
        for (int i = 0; i < request.ReconfigurePrograms.Length; i++)
        {
            ReconfigureSnapshotProgramParams program = changes.ReconfigurePrograms[i] ?? throw RequestException.Client($"reconfigurePrograms[{i}] must not be null");
            if (program.Id == default)
            {
                throw RequestException.Client($"invalid synthetic project handle: {program.Id}");
            }
            if (!reconfigured.Add(program.Id))
            {
                throw RequestException.Client($"synthetic program reconfigured more than once: {program.Id}");
            }
            ProgramRequest parts = ToProgramRequest(program.RootFiles, program.CompilerOptionsInput, program.Options);
            request.ReconfigurePrograms[i] = new APIReconfigureProgramRequest
            {
                ProgramID = program.Id,
                RootFileNames = parts.RootFileNames,
                CompilerOptions = parts.CompilerOptions,
                ProjectReferences = parts.ProjectReferences,
                ConfigFileParsingDiagnostics = parts.Diagnostics,
                ModuleResolverFactory = parts.Factory,
                ModuleResolverID = parts.ModuleResolver,
            };
        }
        foreach (SyntheticProjectID program in changes.RemovePrograms)
        {
            if (reconfigured.Contains(program))
            {
                throw RequestException.Client($"synthetic program cannot be reconfigured and removed: {program}");
            }
            request.RemovePrograms.Add(program);
        }
        if (changes.EnsurePrograms is { } ensure)
        {
            request.EnsureAllPrograms = ensure.All;
            foreach (ID program in ensure.Projects)
            {
                request.EnsurePrograms.Add(program);
            }
        }

        OpenState state = request.OpenState;
        request.CloseProjects.M?.RemoveWhere(path => !state.Projects.Remove(path));
        request.OpenProjects.M?.RemoveWhere(configFileName => !state.Projects.Add(PathKey(configFileName)));
        request.CloseFiles.M?.RemoveWhere(path => !state.Files.Remove(path));
        foreach (PathKey path in request.EnsureFiles.Keys)
        {
            if (!state.Files.Add(path))
            {
                request.OpenFiles.Remove(path);
            }
        }
        return request;
    }

    private readonly record struct ProgramRequest(
        RootedFilePath[] RootFileNames, CompilerOptions CompilerOptions, ProjectReference[]? ProjectReferences, Diagnostic[] Diagnostics, ModuleResolverFactory? Factory, ulong ModuleResolver);

    private ProgramRequest ToProgramRequest(DocumentIdentifier[] rootFiles, TsOptions.RawCompilerOptions? compilerOptions, CreateProgramOptions? options)
    {
        (CompilerOptions finalized, List<Diagnostic>? diagnostics) = compilerOptions?.Finalize(GetCurrentDirectory()) ?? (new CompilerOptions(), null);
        return new ProgramRequest(
            Array.ConvertAll(rootFiles, ToFileName),
            finalized,
            options?.ProjectReferences!,
            [.. diagnostics ?? [], .. Responses.ToDiagnostics(options?.ConfigFileParsingDiagnostics ?? [])],
            options is null ? null : GetModuleResolverFactory(options),
            options?.ModuleResolver ?? 0);
    }

    private void ThrowIfAutoImportsAreMissing(Context ctx, Snapshot snapshot, DocumentIdentifier? file)
    {
        if (file is not { } document)
        {
            return;
        }
        if (ctx.Err() is not null)
        {
            throw ContextError(ctx);
        }
        DocumentUri uri = ToURI(document);
        if (snapshot.GetDefaultProject(uri) is not { } project || snapshot.AutoImportRegistry() is not { } registry
            || !registry.IsPreparedForImportingFile(uri.FileName(), project.ID(), snapshot.UserPreferences()))
        {
            throw RequestException.Client($"could not prepare auto-imports for {document}");
        }
    }

    private void Register(Snapshot snapshot, OpenState openState, IFS? fileSystem)
    {
        ulong handle = snapshot.ID();
        lock (snapshots)
        {
            // Without changes, it is the one that the client has already, and has another reference to now.
            if (snapshots.TryGetValue(handle, out SnapshotData? data))
            {
                data.RefCount++;
            }
            else
            {
                snapshots.Add(handle, new SnapshotData(handle, snapshot, fileSystem, openState));
                return;
            }
        }
        snapshot.Deref();
    }

    private CreateSnapshotResponse GetCurrentLanguageServerSnapshot(Context ctx, GetCurrentLanguageServerSnapshotParams @params)
    {
        if (projectSession is null)
        {
            throw RequestException.Client("getCurrentLanguageServerSnapshot requires an LSP-connected API session");
        }
        Snapshot? baseSnapshot = @params.BaseSnapshot != 0 ? GetSnapshot(@params.BaseSnapshot, retain: true).Snapshot : null;
        try
        {
            lock (languageServerUpdateMu)
            {
                LanguageServerSnapshotChanges changes = @params.Changes ?? new LanguageServerSnapshotChanges();
                RequestedChanges request = ToRequestedChanges(changes, languageServerOpenState);
                request.RemovePrograms.M?.RemoveWhere(program => !createdPrograms.Contains(program));
                foreach (APIReconfigureProgramRequest program in request.ReconfigurePrograms)
                {
                    if (!createdPrograms.Contains(program.ProgramID))
                    {
                        throw RequestException.Client($"synthetic program is not owned by this API session: {program.ProgramID}");
                    }
                }

                (Snapshot? snapshot, Exception? err) = projectSession.APIUpdate(ctx, default, request.ToRequest());
                if (err is not null)
                {
                    throw RequestException.Client("failed to update language server snapshot", err);
                }

                languageServerOpenState = request.OpenState;
                createdPrograms.ExceptWith(changes.RemovePrograms);
                foreach (Project program in snapshot!.CreatedPrograms())
                {
                    createdPrograms.Add(SyntheticID(program));
                }
                CreateSnapshotResponse response = Response(snapshot, baseSnapshot, changes);
                Register(snapshot, request.OpenState, null);
                return response;
            }
        }
        finally
        {
            if (baseSnapshot is not null)
            {
                ReleaseSnapshot(@params.BaseSnapshot);
            }
        }
    }

    private static SyntheticProjectID SyntheticID(Project program) =>
        program.ID().Synthetic() is (var id, true) ? id : throw new InvalidOperationException($"created program has non-synthetic project ID: {program.ID()}");

    /// <summary>Closes what this client opened in the language server.</summary>
    private void ReleaseLanguageServerRefs()
    {
        if (projectSession is null)
        {
            return;
        }
        lock (languageServerUpdateMu)
        {
            OpenState open = languageServerOpenState;
            if (open.Projects.Count == 0 && open.Files.Count == 0 && createdPrograms.Count == 0)
            {
                return;
            }
            (Snapshot? snapshot, Exception? err) = projectSession.APIUpdate(projectSession.WithCurrentLocale(Context.Background), default, new APISnapshotRequest
            {
                CloseProjects = CollectionsUtil.NewSetFromItems<PathKey>([.. open.Projects]),
                CloseFiles = CollectionsUtil.NewSetFromItems<PathKey>([.. open.Files]),
                RemovePrograms = CollectionsUtil.NewSetFromItems<SyntheticProjectID>([.. createdPrograms]),
            });
            if (err is null)
            {
                snapshot!.Deref();
                languageServerOpenState = new OpenState();
                createdPrograms.Clear();
            }
        }
    }

    private object Release(ReleaseParams @params)
    {
        if (@params.Snapshot == 0)
        {
            throw RequestException.Client("empty handle");
        }
        ReleaseSnapshot(@params.Snapshot);
        return true;
    }

    private ProjectResponse? GetDefaultProjectForFile(GetDefaultProjectForFileParams @params)
    {
        Snapshot snapshot = GetSnapshot(@params.Snapshot).Snapshot;
        return snapshot.GetDefaultProject(ToURI(@params.File)) is { } project ? Responses.Project(project) : null;
    }

    private CreateSnapshotResponse Response(Snapshot snapshot, Snapshot? comparedTo, SnapshotRequestChangesParams request)
    {
        var projects = new List<ProjectResponse>();
        SnapshotChanges? changes = null;
        if (comparedTo is null)
        {
            foreach (Project project in snapshot.ProjectCollection.Projects())
            {
                Add(project);
            }
        }
        else
        {
            var removed = new List<ID>();
            var changed = new Dictionary<ID, ProjectFileChanges?>();
            CollectionsUtil.DiffOrderedMaps(
                ProjectsByID(comparedTo),
                ProjectsByID(snapshot),
                (_, project) => Add(project),
                (id, _) => removed.Add(id),
                (id, oldProject, newProject) =>
                {
                    Add(newProject);
                    if (FileChanges(oldProject.Program, newProject.Program) is { } files)
                    {
                        changed.Add(id, files);
                    }
                });
            changes = new SnapshotChanges { ChangedProjects = changed.Count == 0 ? null : changed, RemovedProjects = [.. removed] };
        }
        return new CreateSnapshotResponse { Snapshot = snapshot.ID(), Projects = [.. projects], Changes = changes, Operation = OperationResponse(snapshot, request) };

        void Add(Project project)
        {
            if (project.CommandLine is not null)
            {
                projects.Add(Responses.Project(project));
            }
        }

        static OrderedMap<ID, Project> ProjectsByID(Snapshot snapshot)
        {
            var projects = new OrderedMap<ID, Project>();
            foreach (Project project in snapshot.ProjectCollection.Projects())
            {
                projects.Set(project.ID(), project);
            }
            return projects;
        }
    }

    /// <summary>The files of a program that are not the same any more, or null.</summary>
    private static ProjectFileChanges? FileChanges(Program? from, Program? to)
    {
        if (from == to || from is null)
        {
            return null;
        }
        var changed = new List<PathKey>();
        var deleted = new List<PathKey>();
        Dictionary<PathKey, SourceFile>? files = to?.FilesByPath();
        foreach ((PathKey path, SourceFile file) in from.FilesByPath())
        {
            if (files is null || !files.TryGetValue(path, out SourceFile? current))
            {
                deleted.Add(path);
            }
            else if (current != file)
            {
                changed.Add(path);
            }
        }
        return changed.Count + deleted.Count == 0 ? null : new ProjectFileChanges { ChangedFiles = [.. changed], DeletedFiles = [.. deleted] };
    }

    private SnapshotOperationResponse OperationResponse(Snapshot snapshot, SnapshotRequestChangesParams request)
    {
        var operation = new SnapshotOperationResponse();
        if (request.CreatePrograms is { } create)
        {
            Project[] created = snapshot.CreatedPrograms();
            operation.CreatedPrograms = created.Length == create.Length
                ? Array.ConvertAll(created, SyntheticID)
                : throw new InvalidOperationException("created program result count does not match request");
        }
        if (request.OpenFiles is { } files)
        {
            operation.OpenedFiles = Array.ConvertAll(files, file => new OpenedFileOperationResult
            {
                Project = (snapshot.GetDefaultProject(ToURI(file)) ?? throw new InvalidOperationException("no project found for opened file " + ToFileName(file).AsString())).ID(),
            });
        }
        return operation;
    }

    private FileChangeSummary ToFileChangeSummary(FileNotifications? changes)
    {
        var summary = new FileChangeSummary();
        if (changes is null)
        {
            return summary;
        }
        if (changes.InvalidateAll)
        {
            summary.InvalidateAll = true;
            summary.IncludesWatchChangeOutsideNodeModules = true;
            return summary;
        }
        foreach (DocumentIdentifier file in changes.Changed)
        {
            FileChangeSummary.Add(ref summary.Changed, ToURI(file));
        }
        foreach (DocumentIdentifier file in changes.Created)
        {
            FileChangeSummary.Add(ref summary.Created, ToURI(file));
        }
        foreach (DocumentIdentifier file in changes.Deleted)
        {
            FileChangeSummary.Add(ref summary.Deleted, ToURI(file));
        }
        summary.IncludesWatchChangeOutsideNodeModules = changes.Changed.Length + changes.Created.Length + changes.Deleted.Length != 0;
        return summary;
    }
}
