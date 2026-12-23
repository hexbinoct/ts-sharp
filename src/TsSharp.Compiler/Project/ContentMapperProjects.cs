// Ported from TypeScript v7.1.2: tsc/internal/project/contentmapperproject.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.TsOptions;
using TsSharp.TsPath;

namespace TsSharp.Projects;

/// <summary>
/// contentMapperProjects is the contentmapper.Project for an editor program. It wraps one
/// mapper project per configuration (the root config and any referenced configs) that declares
/// content mappers.
///
/// Editor programs use useSourceOfProjectReference, so a referenced project's content-mapped
/// sources are loaded and transformed directly rather than through its .d.ts outputs. Those
/// sources must be transformed with the referenced config's mappers and options, so a
/// single project for the root config isn't enough. Transforms are routed to the project that
/// owns the mapper; all projects are retained for the lifetime of the consuming program.
/// </summary>
internal sealed class ContentMapperProjects : ContentMapping.Project
{
    private readonly List<ContentMapping.Project> projects = [];
    private readonly Dictionary<Mapper, ContentMapping.Project> byMapper = new(ReferenceEqualityComparer.Instance);
    private readonly List<RootedFilePath> packages = [];

    private ContentMapperProjects()
    {
    }

    /// <summary>
    /// newContentMapperProjects acquires a mapper project for root and each config transitively
    /// referenced from it that declares content mappers. It returns nil if there are none.
    /// </summary>
    internal static ContentMapping.Project? New(Host host, ParsedCommandLine? root, Func<RootedFilePath, ParsedCommandLine?> getReference)
    {
        var projects = new ContentMapperProjects();
        var seen = new HashSet<RootedFilePath>();
        AddConfig(root);
        return projects.projects.Count == 0 ? null : projects;

        void AddConfig(ParsedCommandLine? commandLine)
        {
            if (commandLine is null || !seen.Add(commandLine.ConfigName())) return;
            if (commandLine.ContentMappers() is { Length: > 0 } mappers)
            {
                ContentMapping.Project? project = host.Project(new ProjectSpec
                {
                    ConfigFileName = commandLine.ConfigName(), Mappers = mappers, CompilerOptions = commandLine.CompilerOptions(),
                });
                if (project is null) return;
                projects.projects.Add(project);
                foreach (Mapper mapper in mappers)
                {
                    projects.byMapper[mapper] = project;
                    if (mapper.Package != "" && mapper.ContributionID == "" && !mapper.PackageDirectory.IsEmpty) projects.packages.Add(mapper.PackageDirectory.ResolveFile("package.json"));
                }
            }
            foreach (RootedFilePath reference in commandLine.ResolvedProjectReferencePaths() ?? []) AddConfig(getReference(reference));
        }
    }

    public (string, Exception?) Identity(Mapper mapper) => byMapper.TryGetValue(mapper, out ContentMapping.Project? project) ? project.Identity(mapper) : ("", null);

    public (Result, Exception?) Transform(Mapper mapper, Request request) =>
        byMapper.TryGetValue(mapper, out ContentMapping.Project? project) ? project.Transform(mapper, request) : (default, ContentMapperUtil.ErrProjectUnavailable);

    public (string[]?, Exception?) Identities()
    {
        var result = new List<string>();
        foreach (ContentMapping.Project project in projects)
        {
            (string[]? identities, Exception? err) = project.Identities();
            if (err is not null) return (null, err);
            result.AddRange(identities ?? []);
        }
        WatchUtil.SortAndCompact(result, StringUtil.CompareCodePoints);
        return ([.. result], null);
    }

    public (RootedFilePath[]?, Exception?) WatchedFiles()
    {
        var result = new List<RootedFilePath>(packages);
        var errs = new List<Exception?>();
        foreach (ContentMapping.Project project in projects)
        {
            (RootedFilePath[]? files, Exception? err) = project.WatchedFiles();
            errs.Add(err);
            result.AddRange(files ?? []);
        }
        WatchUtil.SortAndCompact(result, static (a, b) => a.Compare(b));
        return ([.. result], GoErrors.Join([.. errs]));
    }

    public OptionDiagnostic[]? Diagnostics()
    {
        var result = new List<OptionDiagnostic>();
        foreach (ContentMapping.Project project in projects) result.AddRange(project.Diagnostics() ?? []);
        return [.. result];
    }

    public Exception? Refresh() => GoErrors.Join([.. projects.ConvertAll(static project => project.Refresh())]);

    public Exception? Close() => GoErrors.Join([.. projects.ConvertAll(static project => project.Close())]);
}
