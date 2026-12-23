// Ported from TypeScript v7.1.2: tsc/internal/project/projectcollectionbuilder.go (making, updating and deleting projects)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects.Logging;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Diagnostic = TsSharp.Ast.Diagnostic;
using Program = TsSharp.Compiling.Program;
using ProjectValue = TsSharp.Projects.Dirty.Value<TsSharp.Projects.Project>;

namespace TsSharp.Projects;

internal sealed partial class ProjectCollectionBuilder
{
    private bool updateInferredProjectRoots(List<RootedFilePath> rootFileNames, LogTree? logger)
    {
        rootFileNames.RemoveAll(fileName => !isSupportedInInferredProject(fileName));
        ParsedCommandLine? commandLine = inferredProject.Value()?.CommandLine;
        return updateInferredProject(rootFileNames, compilerOptionsForInferredProjects, commandLine?.ProjectReferences(), commandLine?.Errors, inferredContentMappers, logger);
    }

    private ProjectValue updateOrCreateSyntheticProject(SyntheticProjectID projectID, APICreateProgramRequest request, LogTree? logger)
    {
        RootedFilePath[] rootFileNames = [.. request.RootFileNames];
        List<Diagnostic> configFileParsingDiagnostics = [.. request.ConfigFileParsingDiagnostics ?? []];
        (var project, bool loaded) = syntheticProjects.Load(projectID);
        if (!loaded)
        {
            Project syntheticProject = Project.NewSyntheticProject(
                projectID, sessionOptions.CurrentDirectory, request.CompilerOptions!, rootFileNames, request.ProjectReferences, inferredContentMappers, this, logger);
            syntheticProject.CommandLine!.Errors = configFileParsingDiagnostics;
            syntheticProject.moduleResolverFactory = request.ModuleResolverFactory;
            syntheticProject.moduleResolverID = request.ModuleResolverID;
            return syntheticProjects.LoadOrStore(projectID, syntheticProject).entry!;
        }

        Project currentProject = project!.Value()!;
        ParsedCommandLine newCommandLine = Project.NewInferredProjectCommandLine(
            request.CompilerOptions ?? currentProject.CommandLine!.CompilerOptions()!, rootFileNames, request.ProjectReferences, inferredContentMappers,
            currentProject.projectDirectory, @base.CaseSensitivity);
        newCommandLine.Errors = configFileParsingDiagnostics;
        project.ChangeIf(
            p => p.moduleResolverID != request.ModuleResolverID || !commandLinesEqual(p.CommandLine!, newCommandLine),
            p =>
            {
                logger?.Log($"Updating synthetic project config with {rootFileNames.Length} root files");
                p.SetCommandLine(newCommandLine);
                p.moduleResolverFactory = request.ModuleResolverFactory;
                p.moduleResolverID = request.ModuleResolverID;
            });
        return project;
    }

    /// <summary>preserves the current command line when roots/options are unchanged.</summary>
    /// <param name="compilerOptions">Null for those that the project has.</param>
    private bool updateInferredProject(
        List<RootedFilePath> rootFileNames, CompilerOptions? compilerOptions, ProjectReference[]? projectReferences, List<Diagnostic>? configFileParsingDiagnostics,
        Mapper[]? contentMappers, LogTree? logger)
    {
        if (rootFileNames.Count == 0) return deleteInferredProject(logger);
        rootFileNames.Sort(static (a, b) => a.Compare(b));
        RootedFilePath[] roots = [.. rootFileNames];

        if (inferredProject.Value() is not { } project)
        {
            project = Project.NewInferredProject(sessionOptions.CurrentDirectory, compilerOptions, roots, projectReferences, contentMappers, this, logger);
            project.CommandLine!.Errors = configFileParsingDiagnostics ?? [];
            inferredProject.Set(project);
            return true;
        }

        ParsedCommandLine newCommandLine = Project.NewInferredProjectCommandLine(
            compilerOptions ?? project.CommandLine!.CompilerOptions()!, roots, projectReferences, contentMappers, project.projectDirectory, @base.CaseSensitivity);
        newCommandLine.Errors = configFileParsingDiagnostics ?? [];
        return inferredProject.ChangeIf(
            p => !commandLinesEqual(p.CommandLine!, newCommandLine),
            p =>
            {
                logger?.Log($"Updating inferred project config with {roots.Length} root files");
                p.SetCommandLine(newCommandLine);
            });
    }

    private bool deleteInferredProject(LogTree? logger)
    {
        if (inferredProject.Value() is not { } project) return false;
        logger?.Log("Deleting inferred project");
        releaseProjectReferences(project);
        inferredProject.Delete();
        return true;
    }

    /// <summary>For projects without a config file.</summary>
    private static bool commandLinesEqual(ParsedCommandLine a, ParsedCommandLine b)
    {
        return CoreUtil.SliceEqual<RootedFilePath>(a.FileNames(), b.FileNames())
            && CompilerOptions.AreEqual(a.CompilerOptions(), b.CompilerOptions())
            && projectReferencesEqual(a.ProjectReferences() ?? [], b.ProjectReferences() ?? [])
            && diagnosticsEqual(a.Errors, b.Errors)
            && CoreUtil.SliceEqual<Mapper>(a.ContentMappers(), b.ContentMappers());

        static bool projectReferencesEqual(ProjectReference[] a, ProjectReference[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i].Path != b[i].Path || a[i].Circular != b[i].Circular) return false;
            }
            return true;
        }

        static bool diagnosticsEqual(List<Diagnostic>? a, List<Diagnostic>? b)
        {
            if (ReferenceEquals(a, b)) return true;
            if ((a?.Count ?? 0) != (b?.Count ?? 0)) return false;
            for (int i = 0; i < (a?.Count ?? 0); i++)
            {
                if (a![i] != b![i] && !AstUtil.EqualDiagnostics(a[i], b[i])) return false;
            }
            return true;
        }
    }

    private bool isSupportedInInferredProject(RootedFilePath fileName)
    {
        if (fileName.IsDynamic() || CoreUtil.GetScriptKindFromFileName(fileName) != ScriptKind.Unknown) return true;
        if (fileName.AnyExtension([], CaseSensitivity.CaseSensitive) == "" && fs.GetFile(fileName) is { } file && file.IsOverlay()) return true;
        return fileName.ExtensionIsOneOf(inferredContentMapperExtensions);
    }

    private void updateInferredProgram(LogTree? logger)
    {
        if (inferredProject.Value() is not null) updateProgram(inferredProject, logger);
    }

    /// <summary>
    /// updateProgram updates the program for the given project entry if necessary. It returns
    /// a boolean indicating whether the update could have caused any structure-affecting changes.
    /// </summary>
    private bool updateProgram(ProjectValue entry, LogTree? logger)
    {
        bool isDirty = false;
        bool isDeleted = false;
        bool filesChanged = false;
        long startTime = Stopwatch.GetTimestamp();
        string? displayName = null;
        ID projectID = default;
        entry.Locked(entry =>
        {
            // DIVERGENCE: another search may have deleted the project meanwhile. Go would crash.
            if (entry.Value() is not { } project) return;
            projectID = project.ID();
            isDirty = project.dirty;
            if (project.Kind == ProjectKind.Configured)
            {
                ParsedCommandLine? commandLine = configFileRegistryBuilder.AcquireConfigForProject(
                    project.ConfigFileName(), project.configFilePath, projectID, logger?.Fork("Acquiring config for project"));
                if (commandLine is null)
                {
                    isDirty = false;
                    isDeleted = true;
                    return;
                }
                if (project.CommandLine != commandLine)
                {
                    isDirty = true;
                    entry.Change(p => p.SetCommandLine(commandLine));
                }
            }
            if (isDirty && client is not null) displayName = project.DisplayName(sessionOptions.CurrentDirectory);
        });
        if (isDeleted)
        {
            deleteProject(entry, logger);
            return true;
        }
        if (!isDirty) return false;

        if (displayName is not null) client!.ProgressStart(Diagnostics.Project_0, displayName);
        try
        {
            entry.Locked(entry => entry.Change(project => filesChanged = makeProgram(project, logger)));
        }
        finally
        {
            if (displayName is not null) client!.ProgressFinish(Diagnostics.Project_0, displayName);
        }
        logger?.Log($"Program update for {projectID} completed in {since(startTime)}");
        return filesChanged;
    }

    /// <returns>Whether the program has other files than before.</returns>
    private bool makeProgram(Project project, LogTree? logger)
    {
        ProjectCompilerHost? oldHost = project.host;
        Program? oldProgram = project.Program;
        ProjectCheckerPool? oldCheckerPool = project.checkerPool;
        project.host = new ProjectCompilerHost(project, this, logger?.Fork("CompilerHost"));
        CreateProgramResult result = project.CreateProgram(ctx);
        if (contentMapperHost is not null || project.CommandLine!.ContentMappers() is { Length: > 0 } || project.contentMapperWatchedFiles is not null)
        {
            watchContentMappers(project, result.Program);
        }
        project.Program = result.Program;
        project.checkerPool = (ProjectCheckerPool)result.Program.GetCheckerPool();
        project.ProgramUpdateKind = result.UpdateKind;
        project.ProgramLastUpdate = newSnapshotID;
        if (result.UpdateKind == ProgramUpdateKind.Cloned) project.host.sourceFS.seenFiles = oldHost!.sourceFS.seenFiles;
        bool filesChanged = result.UpdateKind == ProgramUpdateKind.NewFiles;
        if (filesChanged) project.programFilesWatch = project.CloneWatchers();
        project.dirty = false;
        project.dirtyFilePath = default;
        releaseDroppedProjectReferences(oldProgram, result.Program, project.ID());
        oldCheckerPool?.Discard();
        return filesChanged;
    }

    private void watchContentMappers(Project project, Program program)
    {
        var watched = new HashSet<RootedFilePath>();
        foreach (Mapper mapper in project.CommandLine!.ContentMappers() ?? [])
        {
            if (mapper.Package != "" && mapper.ContributionID == "" && !mapper.PackageDirectory.IsEmpty) watched.Add(mapper.PackageDirectory.ResolveFile("package.json"));
        }
        if (Array.Exists(program.SourceFiles(), static file => file.ContentMapper() != "") && project.host!.ContentMapperProject() is { } contentMapperProject)
        {
            watched.UnionWith(contentMapperProject.WatchedFiles().Item1 ?? []);
        }
        RootedFilePath[] watchedFiles = [.. watched];
        Array.Sort(watchedFiles, static (a, b) => a.Compare(b));
        project.contentMapperWatch = project.contentMapperWatch.Clone(watchedFiles);
        project.contentMapperWatchedFiles = new Set<PathKey>();
        foreach (RootedFilePath fileName in watchedFiles) project.contentMapperWatchedFiles.Add(toPathKey(fileName));
    }

    private void markFilesChanged(ProjectValue entry, List<PathKey> paths, FileChangeType changeType, LogTree? logger)
    {
        if (paths.Count == 0) return;
        PathKey dirtyFilePath = default;
        entry.ChangeIf(
            p =>
            {
                if (p.Program is null || p.dirty && p.dirtyFilePath.IsEmpty) return false;

                bool dirty = false;
                dirtyFilePath = p.dirtyFilePath;
                foreach (PathKey path in paths)
                {
                    if (p.ContainsFile(path))
                    {
                        dirty = true;
                        // package.json changes can affect module resolution and package
                        // identity (e.g. dedup decisions), so they must always trigger
                        // a full rebuild rather than a single-file clone.
                        if (changeType == FileChangeType.Deleted || path.BaseName() == "package.json" || !dirtyFilePath.IsEmpty && dirtyFilePath != path)
                        {
                            dirtyFilePath = default;
                            break;
                        }
                        dirtyFilePath = path;
                    }
                    else if (p.host is not null &&
                        (changeType == FileChangeType.Created ? p.host.sourceFS.SeenFileOrMissingParentDirectory(path) : p.host.sourceFS.SeenFile(path)))
                    {
                        dirty = true;
                        dirtyFilePath = default;
                        break;
                    }
                }
                return dirty || p.dirtyFilePath != dirtyFilePath;
            },
            p =>
            {
                p.dirty = true;
                p.dirtyFilePath = dirtyFilePath;
                logger?.Log(dirtyFilePath.IsEmpty ? $"Marking project {p.ID()} as dirty" : $"Marking project {p.ID()} as dirty due to changes in {dirtyFilePath}");
            });
    }

    private void releaseProjectReferences(Project project)
    {
        project.Program?.RangeResolvedProjectReference((referencePath, _, _, _) =>
        {
            configFileRegistryBuilder.ReleaseConfigForProject(referencePath, project.ID());
            return true;
        });
    }

    private void deleteProject(ProjectValue project, LogTree? logger)
    {
        // DIVERGENCE: null if two searches found out at the same time that the config file is gone. Go would crash.
        if (project.Value() is not { } value) return;
        logger?.Log($"Deleting {value.Kind} project: {value.ID()}");
        releaseProjectReferences(value);
        if (value.Kind == ProjectKind.Configured) configFileRegistryBuilder.ReleaseConfigForProject(value.ConfigFilePath(), value.ID());
        project.Delete();
    }

    /// <summary>
    /// releaseDroppedProjectReferences releases the config entries for project references
    /// that were present in oldProgram but are no longer referenced by newProgram. Creating
    /// newProgram already re-acquires the config for every reference it still resolves, so
    /// only the dropped references need to be released here.
    /// </summary>
    private void releaseDroppedProjectReferences(Program? oldProgram, Program newProgram, ID projectID)
    {
        if (oldProgram is null || oldProgram == newProgram) return;
        var oldReferences = new HashSet<PathKey>();
        oldProgram.RangeResolvedProjectReference((referencePath, _, _, _) => oldReferences.Add(referencePath) || true);
        if (oldReferences.Count == 0) return;
        newProgram.RangeResolvedProjectReference((referencePath, _, _, _) => oldReferences.Remove(referencePath) || true);
        foreach (PathKey referencePath in oldReferences) configFileRegistryBuilder.ReleaseConfigForProject(referencePath, projectID);
    }
}
