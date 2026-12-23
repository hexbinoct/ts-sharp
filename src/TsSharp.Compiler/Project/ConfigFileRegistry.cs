// Ported from TypeScript v7.1.2: tsc/internal/project/configfileregistry.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs.VfsMatch;
using Mapper = TsSharp.ContentMapping.Mapper;

namespace TsSharp.Projects;

/// <summary>The config files that the projects of a snapshot use, and which open file they are for.</summary>
public sealed class ConfigFileRegistry
{
    /// <summary>configs is a map of config file paths to their entries.</summary>
    internal readonly Dictionary<PathKey, ConfigFileEntry> configs;

    /// <summary>
    /// configFileNames is a map of open file paths to information
    /// about their ancestor config file names. It is only used as
    /// a cache during
    /// </summary>
    internal readonly Dictionary<PathKey, ConfigFileNames> configFileNames;

    /// <summary>
    /// customConfigFileName is the custom config file name preference that was
    /// used when building this registry's configFileNames cache.
    /// </summary>
    internal readonly string customConfigFileName;
    private ConfiguredContentMappers? allConfiguredContentMappers;

    public ConfigFileRegistry() : this([], [], "", null)
    {
    }

    internal ConfigFileRegistry(
        Dictionary<PathKey, ConfigFileEntry> configs, Dictionary<PathKey, ConfigFileNames> configFileNames, string customConfigFileName,
        ConfiguredContentMappers? allConfiguredContentMappers)
    {
        this.configs = configs;
        this.configFileNames = configFileNames;
        this.customConfigFileName = customConfigFileName;
        this.allConfiguredContentMappers = allConfiguredContentMappers;
    }

    internal ConfiguredContentMappers ContentMappers()
    {
        if (allConfiguredContentMappers is not null) return allConfiguredContentMappers;
        var commandLines = new List<ParsedCommandLine>();
        foreach (ConfigFileEntry entry in configs.Values)
        {
            if (entry.commandLine is not null) commandLines.Add(entry.commandLine);
        }
        return allConfiguredContentMappers = ConfiguredContentMappers.Collect(commandLines);
    }

    public ParsedCommandLine? GetConfig(PathKey path) => configs.TryGetValue(path, out ConfigFileEntry? entry) ? entry.commandLine : null;

    internal bool IsTracked(PathKey path) => configs.ContainsKey(path);

    public RootedFilePath GetConfigFileName(PathKey path) => configFileNames.TryGetValue(path, out ConfigFileNames? entry) ? entry.nearestConfigFileName : default;

    public RootedFilePath GetAncestorConfigFileName(PathKey path, RootedFilePath higherThanConfig) =>
        configFileNames.TryGetValue(path, out ConfigFileNames? entry) && entry.ancestors is not null ? entry.ancestors.GetValueOrDefault(higherThanConfig) : default;
}

internal sealed class ConfiguredContentMappers
{
    public string[] extensions = [];
    public ContentMapperSelector[] selectors = [];

    /// <summary>Go: <c>contentMapperSelectorPattern</c>.</summary>
    internal static string? SelectorPattern(string include, string extension)
    {
        string pattern = TsPathUtil.NormalizeSlashes(include);
        if (VfsMatchUtil.IsImplicitGlob(TsPathUtil.GetBaseFileName(pattern))) pattern = TsPathUtil.CombinePaths(pattern, "**/*");
        pattern = pattern.Replace('[', '?').Replace(']', '?').Replace('{', '?').Replace('}', '?');
        if (pattern.ToLowerInvariant().EndsWith(extension.ToLowerInvariant(), StringComparison.Ordinal)) return pattern;
        if (pattern.AsSpan().IndexOfAny('*', '?') < 0) return null;
        if (pattern.EndsWith('*'))
        {
            // Append only after a literal prefix and one terminal wildcard.
            // Broader selectors are safe because the server rechecks claims.
            string last = TsPathUtil.GetBaseFileName(pattern);
            if (last.AsSpan(0, last.Length - 1).IndexOfAny('.', '*', '?') < 0) return pattern + extension;
        }
        return pattern;
    }

    /// <summary>Go: <c>contentMapperSelector</c>.</summary>
    private static ContentMapperSelector Selector(RootedDirectoryPath @base, string pattern, string extension)
    {
        int wildcard = pattern.AsSpan().IndexOfAny('*', '?');
        ReadOnlySpan<char> prefix = wildcard >= 0 ? pattern.AsSpan(0, wildcard) : pattern;
        int baseLength = Math.Max(TsPathUtil.GetRootLength(pattern), prefix.LastIndexOf('/'));
        if (baseLength > 0)
        {
            @base = @base.ResolveDirectory(pattern[..baseLength]);
            pattern = pattern[baseLength..];
            if (pattern.StartsWith('/')) pattern = pattern[1..];
        }
        return new ContentMapperSelector(@base, pattern, extension);
    }

    /// <summary>Go: <c>collectConfiguredContentMappers</c>.</summary>
    internal static ConfiguredContentMappers Collect(List<ParsedCommandLine> commandLines)
    {
        var extensions = new List<string>();
        var selectors = new List<ContentMapperSelector>();
        foreach (ParsedCommandLine commandLine in commandLines)
        {
            foreach (Mapper mapper in commandLine.ContentMappers() ?? [])
            {
                string[] mapperExtensions = mapper.Definition.Extensions ?? [];
                foreach (string extension in mapperExtensions)
                {
                    if (!extensions.Contains(extension)) extensions.Add(extension);
                }
                if (mapper.Definition.Include is not { } includes)
                {
                    foreach (string extension in mapperExtensions) selectors.Add(new ContentMapperSelector(default, ContentMapperSelector.ExtensionPattern(extension), extension));
                    continue;
                }
                foreach (string include in includes)
                {
                    string absolute = TsPathUtil.GetNormalizedAbsolutePath(include, commandLine.BaseDirectory());
                    foreach (string extension in mapperExtensions)
                    {
                        if (SelectorPattern(absolute, extension) is { } pattern) selectors.Add(Selector(commandLine.BaseDirectory(), pattern, extension));
                    }
                }
            }
        }
        if (extensions.Count == 0) return s_none;
        extensions.Sort(StringUtil.CompareCodePoints);
        selectors.Sort();
        return new ConfiguredContentMappers { extensions = [.. extensions], selectors = [.. selectors] };
    }

    private static readonly ConfiguredContentMappers s_none = new();
}

public enum PendingReload
{
    None,
    FileNames,
    Full,
}

internal sealed class ConfigFileEntry : Dirty.Cloneable<ConfigFileEntry>
{
    internal readonly RootedFilePath fileName;
    internal PendingReload pendingReload = PendingReload.Full;
    internal ParsedCommandLine? commandLine;

    /// <summary>
    /// retainingProjects is the set of projects that have called acquireConfig
    /// without releasing it. A config file entry may be acquired by a project
    /// either because it is the config for that project or because it is the
    /// config for a referenced project.
    /// </summary>
    internal HashSet<ID>? retainingProjects;

    /// <summary>
    /// retainingOpenFiles is the set of open files that caused this config to
    /// load during project collection building. This config file may or may not
    /// end up being the config for the default project for these files, but
    /// determining the default project loaded this config as a candidate, so
    /// subsequent calls to `projectCollectionBuilder.findDefaultConfiguredProject`
    /// will use this config as part of the search, so it must be retained.
    /// </summary>
    internal HashSet<PathKey>? retainingOpenFiles;

    /// <summary>
    /// retainingConfigs is the set of config files that extend this one. This
    /// provides a cheap reverse mapping for a project config's
    /// `commandLine.ExtendedSourceFiles()` that can be used to notify the
    /// extending projects when this config changes. An extended config file may
    /// or may not also be used directly by a project, so it's possible that
    /// when this is set, no other fields will be used.
    /// </summary>
    internal HashSet<PathKey>? retainingConfigs;

    /// <summary>rootFilesWatch is a watch for the root files of this config file.</summary>
    internal WatchedFiles<PatternsAndIgnored>? rootFilesWatch;

    private ConfigFileEntry(RootedFilePath fileName) => this.fileName = fileName;

    /// <summary>Go: <c>newConfigFileEntry</c>.</summary>
    internal ConfigFileEntry(bool hasRelativePatternCapability, RootedFilePath fileName)
    {
        this.fileName = fileName;
        rootFilesWatch = new WatchedFiles<PatternsAndIgnored>(
            "root files for " + fileName.AsString(), WatchKind.Create | WatchKind.Change | WatchKind.Delete, hasRelativePatternCapability, WatchUtil.Identity);
    }

    /// <summary>Go: <c>newExtendedConfigFileEntry</c>.</summary>
    internal static ConfigFileEntry Extended(RootedFilePath fileName, PathKey extendingConfigPath) => new(fileName) { retainingConfigs = [extendingConfigPath] };

    public ConfigFileEntry Clone() => new(fileName)
    {
        pendingReload = pendingReload,
        commandLine = commandLine,
        retainingProjects = retainingProjects is null ? null : [.. retainingProjects],
        retainingOpenFiles = retainingOpenFiles is null ? null : [.. retainingOpenFiles],
        retainingConfigs = retainingConfigs is null ? null : [.. retainingConfigs],
        rootFilesWatch = rootFilesWatch,
    };
}

internal sealed class ConfigFileNames : Dirty.Cloneable<ConfigFileNames>
{
    /// <summary>nearestConfigFileName is the file name of the nearest ancestor config file.</summary>
    internal RootedFilePath nearestConfigFileName;

    /// <summary>
    /// ancestors is a map from one ancestor config file path to the next.
    /// For example, if `/a`, `/a/b`, and `/a/b/c` all contain config files,
    /// the fully loaded map will look like:
    ///		{
    ///			"/a/b/c/tsconfig.json": "/a/b/tsconfig.json",
    ///			"/a/b/tsconfig.json": "/a/tsconfig.json"
    ///		}
    /// </summary>
    internal Dictionary<RootedFilePath, RootedFilePath>? ancestors;

    public ConfigFileNames Clone() => new()
    {
        nearestConfigFileName = nearestConfigFileName,
        ancestors = ancestors is null ? null : new Dictionary<RootedFilePath, RootedFilePath>(ancestors),
    };
}
