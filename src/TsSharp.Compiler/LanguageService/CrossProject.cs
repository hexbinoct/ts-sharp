// Ported from TypeScript v7.1.2: tsc/internal/ls/crossproject.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.TsPath;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Program = TsSharp.Compiling.Program;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.LanguageServices;

/// <summary>One project of a session. The same project must be the same object for the whole request.</summary>
public interface Project
{
    /// <summary>The canonical path of the config file (or what stands for it in an inferred project).</summary>
    string Id();

    /// <summary>Null if the project is not loaded.</summary>
    Program GetProgram();

    bool HasFile(RootedFilePath fileName);
}

/// <summary>
/// Gives a request (references, implementations, rename, incoming calls) the projects that it must search. The searches of
/// the projects run in parallel, so all methods can be called by several threads at the same time, except
/// <see cref="GetProjectsLoadingProjectTree"/>, which the thread of the request calls while no search runs.
/// <para>
/// The searches run on threads of the pool. A method that waits there must not wait for work that needs another thread of
/// the pool: it may wait for a lock whose owner can finish alone, or for a <see cref="IWorkGroup"/> (which runs what it waits for).
/// </para>
/// </summary>
public interface CrossProjectOrchestrator
{
    /// <summary>The project of the language service that got the request.</summary>
    Project GetDefaultProject();

    /// <summary>All loaded projects that contain the file of the request, in the order in which their results are shown.</summary>
    Project[] GetAllProjectsForInitialRequest();

    /// <summary>A new language service for the use of one thread. Null if the project cannot be loaded, or does not have the file.</summary>
    LanguageService GetLanguageServiceForProjectWithFile(Context ctx, Project project, DocumentUri uri);

    /// <summary>The projects of a file that another project defines something in; loads its configured project if necessary.</summary>
    (Project[] projects, Exception err) GetProjectsForFile(Context ctx, DocumentUri uri);

    /// <summary>
    /// Loads the projects that reference one of the given projects (by config file), directly or not, and enumerates all projects
    /// of the session in their order. The caller queues searches during the enumeration, which can start at once.
    /// </summary>
    IEnumerable<Project> GetProjectsLoadingProjectTree(Context ctx, IReadOnlySet<PathKey> requestedProjectTrees);
}

internal sealed class projectAndTextDocumentPosition
{
    public Project project;
    public LanguageService ls;
    public DocumentUri Uri;
    public Position Position;
    public SymbolAndEntriesData? symbolData;
    public bool forOriginalLocation;
}

public sealed partial class LanguageService
{
    /// <summary>Go: <c>handleCrossProject</c>. The state of its closures is in <see cref="crossProjectSearch{Req, Resp}"/>.</summary>
    internal (Resp result, Exception err) handleCrossProject<Req, Resp>(
        Context ctx,
        Req @params,
        CrossProjectOrchestrator orchestrator,
        Func<LanguageService, Context, Req, SymbolAndEntriesData, symbolEntryTransformOptions, (Resp, Exception)> symbolAndEntriesToResp,
        Func<List<Resp>, Resp> combineResults,
        bool isRename,
        bool implementations,
        symbolEntryTransformOptions options,
        SymbolAndEntriesData? defaultProjectData) where Req : HasTextDocumentPosition
    {
        // Single project
        if (orchestrator == null)
        {
            var data = defaultProjectData ?? provideSymbolsAndEntries(ctx, @params.TextDocumentURI(), @params.TextDocumentPosition(), isRename, implementations).data;
            return symbolAndEntriesToResp(this, ctx, @params, data, options);
        }
        return new crossProjectSearch<Req, Resp>(ctx, @params, orchestrator, symbolAndEntriesToResp, combineResults, isRename, implementations, options)
            .Run(this, defaultProjectData);
    }

    private sealed class crossProjectSearch<Req, Resp>(
        Context ctx,
        Req @params,
        CrossProjectOrchestrator orchestrator,
        Func<LanguageService, Context, Req, SymbolAndEntriesData, symbolEntryTransformOptions, (Resp, Exception)> symbolAndEntriesToResp,
        Func<List<Resp>, Resp> combineResults,
        bool isRename,
        bool implementations,
        symbolEntryTransformOptions options) where Req : HasTextDocumentPosition
    {
        private sealed class projectResponse
        {
            public bool complete;
            public Resp result;
            public bool forOriginalLocation;
        }

        private readonly Project defaultProject = orchestrator.GetDefaultProject();
        private readonly Project[] allProjects = orchestrator.GetAllProjectsForInitialRequest();

        /// <summary>By the id of the project; a project is searched once.</summary>
        private readonly ConcurrentDictionary<string, projectResponse> results = new();

        private readonly Lock mu = new(); // for err and panicsOccurred
        private readonly List<Exception> panicsOccurred = [];
        private Exception err;

        private nonLocalDefinition defaultDefinition; // set by the search of the default project only
        private IWorkGroup wg = CoreUtil.NewWorkGroup(0);

        private bool canSearchProject(Project project) => !results.ContainsKey(project.Id());

        private void enqueueItem(projectAndTextDocumentPosition item)
        {
            var response = new projectResponse();
            if (results.TryAdd(item.project.Id(), response))
            {
                wg.Queue(() => processItem(item, response));
            }
        }

        private void processItem(projectAndTextDocumentPosition item, projectResponse response)
        {
            if (ctx.Err() != null)
            {
                return;
            }
            try
            {
                search(item, response);
            }
            catch (Exception e)
            {
                lock (mu)
                {
                    panicsOccurred.Add(e);
                }
            }
        }

        private void search(projectAndTextDocumentPosition item, projectResponse response)
        {
            // Process the item
            // Get the language service now if there is none
            var ls = item.ls ?? orchestrator.GetLanguageServiceForProjectWithFile(ctx, item.project, item.Uri);
            if (ls == null)
            {
                return;
            }
            var (data, ok) = item.symbolData is { } symbolData ? (symbolData, true) : ls.provideSymbolsAndEntries(ctx, item.Uri, item.Position, isRename, implementations);
            if (ctx.Err() != null)
            {
                return;
            }
            if (ok)
            {
                foreach (var entry in data.SymbolsAndEntries)
                {
                    // Find the default definition that can be in another project
                    // Later we will use this load ancestor tree that references this location and expand search
                    if (item.project == defaultProject && defaultDefinition == null)
                    {
                        defaultDefinition = ls.getNonLocalDefinition(ctx, entry);
                    }
                    ls.forEachOriginalDefinitionLocation(ctx, entry, (uri, position) =>
                    {
                        // Get default configured project for this file
                        var (defProjects, errProjects) = orchestrator.GetProjectsForFile(ctx, uri);
                        if (errProjects != null)
                        {
                            return;
                        }
                        foreach (var defProject in defProjects)
                        {
                            // Optimization: don't enqueue if will be discarded
                            if (canSearchProject(defProject))
                            {
                                enqueueItem(new projectAndTextDocumentPosition
                                {
                                    project = defProject,
                                    Uri = uri,
                                    Position = position,
                                    forOriginalLocation = true,
                                });
                            }
                        }
                    });
                }
            }

            var (result, errSearch) = symbolAndEntriesToResp(ls, ctx, @params, data, options);
            if (errSearch == null)
            {
                response.complete = true;
                response.result = result;
                response.forOriginalLocation = item.forOriginalLocation;
            }
            else
            {
                lock (mu)
                {
                    err ??= errSearch;
                }
            }
        }

        public (Resp result, Exception err) Run(LanguageService defaultLs, SymbolAndEntriesData? defaultProjectData)
        {
            // Initial set of projects and locations in the queue, starting with default project
            var initialItem = new projectAndTextDocumentPosition
            {
                project = defaultProject,
                ls = defaultLs,
                Uri = @params.TextDocumentURI(),
                Position = @params.TextDocumentPosition(),
                symbolData = defaultProjectData,
            };
            var initialResponse = new projectResponse();
            results[defaultProject.Id()] = initialResponse;
            foreach (var project in allProjects)
            {
                if (project != defaultProject)
                {
                    enqueueItem(new projectAndTextDocumentPosition
                    {
                        project = project,
                        // TODO!! symlinks need to change the URI
                        Uri = @params.TextDocumentURI(),
                        Position = @params.TextDocumentPosition(),
                    });
                }
            }
            // PERF: this thread would only wait, so it searches the default project. A single project needs no other thread.
            processItem(initialItem, initialResponse);

            // Outer loop - to complete work if more is added after completing existing queue
            while (true)
            {
                // Process existing known projects first
                wg.RunAndWait();
                // No need to use mu here since we are not in parallel at this point
                if (panicsOccurred.Count == 1)
                {
                    ExceptionDispatchInfo.Throw(panicsOccurred[0]);
                }
                if (panicsOccurred.Count > 1)
                {
                    throw new AggregateException("Panics occurred during cross-project handling", panicsOccurred);
                }
                if (ctx.Err() is { } canceled)
                {
                    return (default, canceled);
                }
                if (err != null)
                {
                    return (default, err);
                }

                wg = CoreUtil.NewWorkGroup(0);
                bool hasMoreWork = false;
                if (defaultDefinition != null)
                {
                    var requestedProjectTrees = new HashSet<PathKey>();
                    foreach (var (key, response) in results)
                    {
                        if (response.complete)
                        {
                            requestedProjectTrees.Add(TsPathUtil.PathKeyFromCanonical(key));
                        }
                    }

                    // Load more projects based on default definition found
                    foreach (var loadedProject in orchestrator.GetProjectsLoadingProjectTree(ctx, requestedProjectTrees))
                    {
                        if (ctx.Err() is { } canceledWhileLoading)
                        {
                            return (default, canceledWhileLoading);
                        }

                        // Can loop forever without this (enqueue here, dequeue above, repeat)
                        if (!canSearchProject(loadedProject) || loadedProject.GetProgram() == null)
                        {
                            continue;
                        }

                        // Enqueue the project and location for further processing
                        if (positionIn(loadedProject) is { } position)
                        {
                            enqueueItem(new projectAndTextDocumentPosition
                            {
                                project = loadedProject,
                                Uri = position.TextDocumentURI(),
                                Position = position.TextDocumentPosition(),
                            });
                            hasMoreWork = true;
                        }
                    }
                }
                if (!hasMoreWork)
                {
                    break;
                }
            }

            var responses = getResults();
            // Single result, return that directly
            return (results.Count > 1 ? combineResults(responses) : responses.Count > 0 ? responses[0] : default, null);
        }

        /// <summary>The definition, its source or its generated declaration: whichever is in the project.</summary>
        private HasTextDocumentPosition positionIn(Project project)
        {
            if (project.HasFile(defaultDefinition.TextDocumentURI().FileName()))
            {
                return defaultDefinition;
            }
            if (defaultDefinition.GetSourcePosition() is { } sourcePos && project.HasFile(sourcePos.TextDocumentURI().FileName()))
            {
                return sourcePos;
            }
            if (defaultDefinition.GetGeneratedPosition() is { } generatedPos && project.HasFile(generatedPos.TextDocumentURI().FileName()))
            {
                return generatedPos;
            }
            return null;
        }

        /// <summary>
        /// The results in their order: of the default project, of the other projects with the file, of the projects found from the
        /// default definition, and of those found from original locations. Within the last two groups Go has the random order of
        /// a map; here it is that of the ids.
        /// </summary>
        private List<Resp> getResults()
        {
            var ordered = new List<Resp>();
            var seenProjects = new HashSet<string>();
            add(defaultProject.Id());
            foreach (var project in allProjects)
            {
                add(project.Id());
            }
            var ids = new List<string>(results.Keys);
            GoSort.SortFunc(ids, StringUtil.CompareCodePoints);
            foreach (bool forOriginalLocation in (ReadOnlySpan<bool>)[false, true])
            {
                foreach (string id in ids)
                {
                    if (results[id].forOriginalLocation == forOriginalLocation)
                    {
                        add(id);
                    }
                }
            }
            return ordered;

            void add(string id)
            {
                if (seenProjects.Add(id) && results.TryGetValue(id, out var response) && response.complete)
                {
                    ordered.Add(response.result);
                }
            }
        }
    }
}

public static partial class LanguageServiceUtil
{
    internal static void combineLocationArray<T>(List<T> combined, T[] locations, HashSet<Location> seen) where T : HasLocation
    {
        foreach (var loc in locations)
        {
            if (seen.Add(loc.GetLocation()))
            {
                combined.Add(loc);
            }
        }
    }

    internal static Location[] combineResponseLocations<T>(List<T> results) where T : HasLocations
    {
        var combined = new List<Location>();
        var seenLocations = new HashSet<Location>();
        foreach (var resp in results)
        {
            if (resp.GetLocations() is { } locations)
            {
                combineLocationArray(combined, locations, seenLocations);
            }
        }
        return combined.ToArray();
    }

    internal static LocationsOrNull combineReferences(List<LocationsOrNull> results) => combineResponseLocations(results);

    internal static VSReferenceItemsOrNull combineVSReferences(List<VSReferenceItemsOrNull> results)
    {
        var combined = new List<VSReferenceItem>();
        // Re-number IDs across projects to maintain unique IDs and correct definition references
        foreach (var resp in results)
        {
            if (resp.VSReferenceItems is not { } items)
            {
                continue;
            }
            // Map old IDs to new IDs for this batch
            var idMap = new Dictionary<int, int>();
            foreach (var item in items)
            {
                int newId = combined.Count;
                idMap[item.VSId] = newId;
                combined.Add(new VSReferenceItem
                {
                    VSId = newId,
                    VSDefinitionId = item.VSDefinitionId is { } definitionId ? idMap.GetValueOrDefault(definitionId) : null,
                    VSKind = item.VSKind,
                    VSLocation = item.VSLocation,
                    VSDefinitionText = item.VSDefinitionText,
                    VSProjectName = item.VSProjectName,
                    VSContainingType = item.VSContainingType,
                });
            }
        }
        return combined.ToArray();
    }

    internal static LocationOrLocationsOrDefinitionLinksOrNull combineImplementations(List<LocationOrLocationsOrDefinitionLinksOrNull> results)
    {
        var combined = new List<LocationLink>();
        var seenLocations = new HashSet<Location>();
        foreach (var resp in results)
        {
            if (resp.DefinitionLinks is { } definitionLinks)
            {
                combineLocationArray(combined, definitionLinks, seenLocations);
            }
            else if (resp.Locations != null)
            {
                return combineResponseLocations(results);
            }
        }
        return combined.ToArray();
    }

    internal static WorkspaceEditOrNull combineRenameResponse(List<WorkspaceEditOrNull> results)
    {
        var combined = new Dictionary<DocumentUri, List<TextEdit>>();
        var seenChanges = new Dictionary<DocumentUri, HashSet<Range>>();
        var documentChanges = new List<TextDocumentEditOrCreateFileOrRenameFileOrDeleteFile>();
        var seenRenames = new HashSet<(DocumentUri, DocumentUri)>();

        foreach (var resp in results)
        {
            foreach (var change in resp.WorkspaceEdit?.DocumentChanges ?? [])
            {
                if (change.RenameFile is not { } renameFile || seenRenames.Add((renameFile.OldUri, renameFile.NewUri)))
                {
                    documentChanges.Add(change);
                }
            }
            foreach (var (doc, changes) in resp.WorkspaceEdit?.Changes ?? [])
            {
                if (!seenChanges.TryGetValue(doc, out var seenSet))
                {
                    seenChanges.Add(doc, seenSet = []);
                    combined.Add(doc, []);
                }
                foreach (var change in changes)
                {
                    if (seenSet.Add(change.Range))
                    {
                        combined[doc].Add(change);
                    }
                }
            }
        }
        if (documentChanges.Count == 0 && combined.Count == 0)
        {
            return default;
        }
        var workspaceEdit = new WorkspaceEdit();
        if (documentChanges.Count > 0)
        {
            workspaceEdit.DocumentChanges = documentChanges.ToArray();
        }
        if (combined.Count > 0)
        {
            workspaceEdit.Changes = new Dictionary<DocumentUri, TextEdit[]>(combined.Count);
            foreach (var (doc, changes) in combined)
            {
                workspaceEdit.Changes.Add(doc, changes.ToArray());
            }
        }
        return workspaceEdit;
    }

    internal static CallHierarchyIncomingCallsOrNull combineIncomingCalls(List<CallHierarchyIncomingCallsOrNull> results)
    {
        var combined = new List<CallHierarchyIncomingCall>();
        var seenCalls = new HashSet<Location>();
        foreach (var resp in results)
        {
            foreach (var call in resp.CallHierarchyIncomingCalls ?? [])
            {
                if (seenCalls.Add(call.From.GetLocation()))
                {
                    combined.Add(call);
                }
            }
        }
        return combined.ToArray();
    }
}
