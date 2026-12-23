// The parts of tsc/internal/project of TypeScript v7.1.2 that one project at a time needs: compilerhost.go,
// project.go (CreateProgram), projectcollectionbuilder.go and configfileregistrybuilder.go (which project has a file).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.Parsing;
using TsSharp.Projects;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.CachedVfs;
using Diagnostics = TsSharp.DiagnosticMessages.Diagnostics;
using DiagnosticMessage = TsSharp.DiagnosticMessages.Message;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.Lsp;

public sealed partial class SingleProjectSession
{
    /// <summary>Lib files are parsed once per process. Only the embedded ones: their text cannot change.</summary>
    private static readonly ConcurrentDictionary<(RootedFilePath, bool, bool), SourceFile> s_libFiles = new();

    private static readonly ProjectName s_inferredProject = new("/dev/null/inferred");

    /// <summary>Files that may have another text on disk than when <see cref="_project"/> read them.</summary>
    private readonly HashSet<PathKey> _staleFiles = [];

    private sealed record ProjectName(string Name) : ProjectID
    {
        public string String() => Name;
    }

    /// <summary>A program, and what it takes to make the next one from it. Does not change.</summary>
    private sealed record LoadedProject(ProjectName Id, Program Program, Dictionary<PathKey, ParsedFile> ParsedFiles)
    {
        internal ProjectCheckerPool CheckerPool => (ProjectCheckerPool)Program.GetCheckerPool();
    }

    /// <param name="IsFromDisk">Not from an open file.</param>
    private sealed record ParsedFile(SourceFileParseOptions Options, ScriptKind Kind, string Text, bool IsFromDisk, SourceFile File);

    // ---- the project of the session ----------------------------------------------------------------------------

    /// <summary>Makes <see cref="_project"/> the project of the file, with all changes so far.</summary>
    private LoadedProject? UpdateProject(RootedFilePath fileName)
    {
        (LoadedProject? project, RootedFilePath? config) = FindProject(_fs, _configs, fileName, _project);
        ThrowIfProjectSystemIsNeeded(NameOf(config));
        if (project is null)
        {
            PathKey key = KeyOf(fileName);
            // A closed file that the open ones do not import is a root, too.
            if (config is null && !_fs.Overlays.ContainsKey(key) && (_project is null || _project.Id != s_inferredProject || _project.Program.GetSourceFileByPath(key) is null))
            {
                _closedRoots.TryAdd(key, fileName);
            }
            project = Bring(config);
            if (config is null && project.Program.GetSourceFileByPath(key) is null && !_fs.Overlays.ContainsKey(key) && _closedRoots.TryAdd(key, fileName)) project = Bring(null);
        }
        if (!ReferenceEquals(project, _project))
        {
            _project?.CheckerPool.Discard();
            RegistryProgramChanged(project.Id, _project is null || _project.Id != project.Id || !_project.Program.HasSameFileNames(project.Program));
            _project = project;
        }
        _isStructureDirty = false;
        _changedFiles.Clear();
        _staleFiles.Clear();
        return project;
    }

    /// <summary>The project of the config file, or that of the files without one, from <see cref="_project"/> if that is the same project.</summary>
    private LoadedProject Bring(RootedFilePath? config)
    {
        ProjectName name = NameOf(config);
        RootedFilePath[] roots = config is null ? InferredRoots(_fs, _configs, _closedRoots.Values) : [];
        if (_project is not null && _project.Id == name && !_isStructureDirty
            && (config is { } file ? ReferenceEquals(_project.Program.CommandLine(), _configs.Get(file)) : HasSameFiles(_project.Program.CommandLine().FileNames(), roots)))
        {
            LoadedProject project = _project;
            foreach (PathKey changed in _changedFiles)
            {
                if (project.Program.GetSourceFileByPath(changed) is null) continue;
                (project, bool isReused) = Update(project, changed);
                if (!isReused) break; // It has all changes then.
            }
            return project;
        }
        return Load(_fs, _configs, config, roots, _project, _staleFiles);
    }

    private static bool HasSameFiles(RootedFilePath[] a, RootedFilePath[] b) => a.AsSpan().SequenceEqual(b);

    private ProjectName NameOf(RootedFilePath? config) => config is { } file ? new ProjectName(KeyOf(file).AsString()) : s_inferredProject;

    private (LoadedProject project, bool isReused) Update(LoadedProject old, PathKey changed)
    {
        string name = DisplayName(old.Id == s_inferredProject ? null : old.Program.CommandLine().ConfigName());
        _init?.Client.ProgressStart(Diagnostics.Project_0, name);
        try
        {
            var host = new ProjectHost(this, _fs, _configs, old, _staleFiles);
            // Building a program is not canceled with a request: the next one would have to start again.
            (Program program, _, bool isReused, Exception? err) = old.Program.UpdateProgram(Context.Background, changed, host, static program => new ProjectCheckerPool(null, program), null);
            // The files of the old program are still in use then.
            if (isReused) foreach ((PathKey key, ParsedFile file) in old.ParsedFiles) host.ParsedFiles.TryAdd(key, file);
            return (Finish(old.Id, program, err, host), isReused);
        }
        finally
        {
            _init?.Client.ProgressFinish(Diagnostics.Project_0, name);
        }
    }

    /// <summary>Go: <c>(*Project).CreateProgram</c>. Runs on any thread.</summary>
    /// <param name="old">For the files that it has parsed.</param>
    /// <param name="stale">The files of <paramref name="old"/> to read again; null to read all again, unless they are open.</param>
    private LoadedProject Load(OverlayFS fs, Configs configs, RootedFilePath? config, RootedFilePath[] roots, LoadedProject? old, HashSet<PathKey>? stale)
    {
        string name = DisplayName(config);
        _init?.Client.ProgressStart(Diagnostics.Project_0, name);
        try
        {
            var host = new ProjectHost(this, fs, configs, old, stale);
            (Program program, Exception? err) = CompilerUtil.NewProgram(Context.Background, new ProgramOptions
            {
                Host = host,
                Config = config is { } file ? configs.Get(file) : TsOptionsUtil.NewParsedCommandLine(_inferredOptions, roots, null, _currentDirectory, fs.CaseSensitivity()),
                UseSourceOfProjectReference = true,
                CreateCheckerPool = static program => new ProjectCheckerPool(null, program),
            });
            return Finish(NameOf(config), program, err, host);
        }
        finally
        {
            _init?.Client.ProgressFinish(Diagnostics.Project_0, name);
        }
    }

    private static LoadedProject Finish(ProjectName id, Program program, Exception? err, ProjectHost host)
    {
        host.Freeze();
        if (err is not null) throw new InvalidOperationException("cannot create the program: " + err.Message, err);
        program.BindSourceFiles(); // Go: (*Project).CreateProgram. Some features read symbols without a checker.
        return new LoadedProject(id, program, new Dictionary<PathKey, ParsedFile>(host.ParsedFiles));
    }

    /// <summary>Go: <c>(*Project).DisplayName</c>.</summary>
    private string DisplayName(RootedFilePath? config)
    {
        if (config is not { } file) return _currentDirectory.BaseName();
        (RelativePath relative, bool ok) = CaseSensitivity.CaseInsensitive.RelativePathFromDirectory(_currentDirectory, file);
        return ok ? relative.AsString() : file.AsString();
    }

    // ---- which project has a file ------------------------------------------------------------------------------

    /// <summary>
    /// The project whose config file has the file, or whose program does. A project is not loaded here if its file list has the
    /// file; otherwise it has to be, and is then given back. Both results are null if no config file has the file.
    /// Go: <c>findOrCreateDefaultConfiguredProjectWorker</c>. Runs on any thread.
    /// </summary>
    /// <param name="current">The project of the session. It is preferred for a file that no config file is responsible for.</param>
    private (LoadedProject? project, RootedFilePath? config) FindProject(OverlayFS fs, Configs configs, RootedFilePath fileName, LoadedProject? current)
    {
        PathKey key = fs.CaseSensitivity().PathKey(fileName.AsPath());
        if (configs.TryGetProjectOf(key, out RootedFilePath? known)) return (null, known);
        LoadedProject? loaded = null;
        RootedFilePath? found = null;
        foreach ((RootedFilePath config, ParsedCommandLine commandLine) in configs.Candidates(fileName))
        {
            // A solution config can still lead to a match through its references.
            if (commandLine.FileNames().Length == 0) continue;
            if (commandLine.FilePaths().Has(key))
            {
                found = config;
                break;
            }
            if (commandLine.CompilerOptions()!.Composite == Tristate.TSTrue) continue;
            if (ThrowsWithoutProjectSystem) throw new NotImplementedException($"port: project (whether {config.AsString()} has {fileName.AsString()})");
            LoadedProject candidate = current is not null && current.Id == NameOf(config) ? current : Load(fs, configs, config, [], current, null);
            if (candidate.Program.GetSourceFileByPath(key) is null || candidate.Program.IsSourceFromProjectReference(key)) continue;
            (found, loaded) = (config, ReferenceEquals(candidate, current) ? null : candidate);
            break;
        }
        if (found is null && current is not null && current.Id != s_inferredProject && current.Program.GetSourceFileByPath(key) is not null)
        {
            // A file of a package, or a lib file. Go puts it in a second project when it is opened.
            if (ThrowsWithoutProjectSystem && fs.Overlays.ContainsKey(key)) throw new NotImplementedException($"port: project (the project of {fileName.AsString()})");
            return (null, current.Program.CommandLine().ConfigName());
        }
        configs.SetProjectOf(key, found);
        return (loaded, found);
    }

    /// <summary>The open files that have no config file, and the given ones. Runs on any thread.</summary>
    private RootedFilePath[] InferredRoots(OverlayFS fs, Configs configs, IEnumerable<RootedFilePath> closed)
    {
        var files = new List<RootedFilePath>();
        foreach ((PathKey key, Overlay overlay) in fs.Overlays)
        {
            // Whether the program of a config file has it is found out only when it is asked for.
            if (!configs.TryGetProjectOf(key, out RootedFilePath? config))
            {
                foreach ((RootedFilePath candidate, ParsedCommandLine commandLine) in configs.Candidates(overlay.Name))
                {
                    if (!commandLine.FilePaths().Has(key)) continue;
                    config = candidate;
                    break;
                }
            }
            if (config is null) files.Add(overlay.Name);
        }
        files.AddRange(closed);
        // Go: isSupportedInInferredProject. An open file without an extension is one, too.
        files.RemoveAll(file => !file.IsDynamic() && CoreUtil.GetScriptKindFromFileName(file) == ScriptKind.Unknown
            && !(fs.Overlays.ContainsKey(fs.CaseSensitivity().PathKey(file.AsPath())) && file.AnyExtension([], CaseSensitivity.CaseSensitive) == ""));
        files.Sort(static (a, b) => a.Compare(b));
        return [.. files];
    }

    private void ThrowIfProjectSystemIsNeeded(ProjectName wanted)
    {
        if (!ThrowsWithoutProjectSystem) return;
        if (_project is not null && _project.Id != wanted) throw new NotImplementedException($"port: project (a second project, {wanted.Name})");
        foreach (Overlay overlay in _fs.Overlays.Values)
        {
            (_, RootedFilePath? config) = FindProject(_fs, _configs, overlay.Name, null);
            if (NameOf(config) != wanted) throw new NotImplementedException($"port: project (a second project, {NameOf(config).Name})");
            if (config is not { } file) continue;
            ParsedCommandLine commandLine = _configs.Get(file)!;
            if (commandLine.ProjectReferences() is { Length: > 0 }) throw new NotImplementedException($"port: project (references of {file.AsString()})");
            if (commandLine.ContentMappers() is { Length: > 0 }) throw new NotImplementedException($"port: project (content mappers of {file.AsString()})");
        }
    }

    /// <summary>
    /// The config files as they were at some time, read when they are asked for. A new instance takes its place when one may have
    /// changed, or other files may exist. Used by many threads. Go: <c>ConfigFileRegistry</c>.
    /// </summary>
    private sealed class Configs(OverlayFS fs)
    {
        private readonly ConcurrentDictionary<PathKey, ParsedCommandLine?> _parsed = new();
        private readonly Execute.Tsc.ExtendedConfigCache _extended = new();
        private readonly ConcurrentDictionary<PathKey, RootedFilePath?> _projectOf = new();
        private readonly ConcurrentDictionary<PathKey, bool> _files = new();

        /// <summary>Whether the file is one of those that were read, or were missing.</summary>
        internal bool IsConfigFile(PathKey key) => _files.ContainsKey(key);

        internal bool TryGetProjectOf(PathKey key, out RootedFilePath? config) => _projectOf.TryGetValue(key, out config);

        internal void SetProjectOf(PathKey key, RootedFilePath? config) => _projectOf[key] = config;

        internal ParsedCommandLine? Get(RootedFilePath config)
        {
            PathKey key = fs.CaseSensitivity().PathKey(config.AsPath());
            // Two threads may parse the same file; all get the first result, because it is compared by identity.
            return _parsed.TryGetValue(key, out ParsedCommandLine? commandLine) ? commandLine : _parsed.GetOrAdd(key, Parse(config, key));
        }

        private ParsedCommandLine? Parse(RootedFilePath config, PathKey key)
        {
            _files.TryAdd(key, true);
            (ParsedCommandLine? commandLine, _) = TsOptionsUtil.GetParsedCommandLineOfConfigFilePath(config, key, null, null, TsOptionsUtil.NewDefaultParseConfigHost(fs), _extended);
            foreach (RootedFilePath extended in commandLine?.ExtendedSourceFiles() ?? []) _files.TryAdd(fs.CaseSensitivity().PathKey(extended.AsPath()), true);
            return commandLine;
        }

        /// <summary>The config files that may have the file, in the order in which Go asks them: the nearest one, what it references, and then the same for those above it.</summary>
        internal IEnumerable<(RootedFilePath config, ParsedCommandLine commandLine)> Candidates(RootedFilePath fileName)
        {
            if (fileName.IsDynamic()) yield break;
            var visited = new HashSet<PathKey>();
            for (RootedFilePath? nearest = FindConfig(fileName, isConfig: false); nearest is { } root; nearest = FindConfig(root, isConfig: true))
            {
                var queue = new Queue<RootedFilePath>();
                queue.Enqueue(root);
                while (queue.TryDequeue(out RootedFilePath config))
                {
                    if (!visited.Add(fs.CaseSensitivity().PathKey(config.AsPath())) || Get(config) is not { } commandLine) continue;
                    yield return (config, commandLine);
                    foreach (RootedFilePath reference in commandLine.ResolvedProjectReferencePaths() ?? []) queue.Enqueue(reference);
                }
                if (Get(root)?.CompilerOptions()?.DisableSolutionSearching == Tristate.TSTrue) yield break;
            }
        }

        /// <summary>Go: <c>computeConfigFileName</c>.</summary>
        private RootedFilePath? FindConfig(RootedFilePath fileName, bool isConfig)
        {
            // Above a tsconfig.json, a jsconfig.json next to it comes first.
            bool skipTsConfig = isConfig, skipJsConfig = isConfig && fileName.BaseName() != "tsconfig.json";
            for (RootedDirectoryPath directory = fileName.Directory(); ;)
            {
                if (!skipTsConfig && directory.ResolveFile("tsconfig.json") is var tsConfig && fs.FileExists(tsConfig)) return tsConfig;
                if (!skipJsConfig && directory.ResolveFile("jsconfig.json") is var jsConfig && fs.FileExists(jsConfig)) return jsConfig;
                if (directory.BaseName() == "node_modules") return null;
                skipTsConfig = skipJsConfig = false;
                RootedDirectoryPath parent = directory.AsPath().Directory();
                if (parent == directory) return null;
                directory = parent;
            }
        }
    }

    /// <summary>Go: <c>project.compilerHost</c>.</summary>
    private sealed class ProjectHost(SingleProjectSession session, OverlayFS fs, Configs configs, LoadedProject? old, HashSet<PathKey>? stale) : CompilerHost
    {
        internal readonly ConcurrentDictionary<PathKey, ParsedFile> ParsedFiles = new();
        private LoadedProject? _old = old;
        private readonly CachedFS _cachedFS = CachedFS.From(fs);
        private readonly RootedDirectoryPath[] _watchedDirectories = stale is null ? [] : session.WatchedDirectories;

        /// <summary>
        /// For when the program is made. The program keeps its host, which must not keep the program before it, and thereby all
        /// that ever were. Go: <c>freeze</c>.
        /// </summary>
        internal void Freeze() => _old = null;

        /// <summary>Whether the text on disk is the one that was read before.</summary>
        private bool IsUnchanged(SourceFileParseOptions file)
        {
            if (stale is null || stale.Contains(file.PathKey) || file.PathKey.AsString().Contains("/node_modules/", StringComparison.Ordinal)) return false;
            foreach (RootedDirectoryPath directory in _watchedDirectories)
            {
                if (fs.CaseSensitivity().ContainsPath(directory, file.FileName.AsPath())) return true;
            }
            return false;
        }

        public IFS FS() => _cachedFS;

        public RootedDirectoryPath DefaultLibraryPath() => Bundled.BundledUtil.LibDirectoryPath();

        public void Trace(DiagnosticMessage msg, params object[] args)
        {
        }

        public SourceFile? GetSourceFile(SourceFileParseOptions opts)
        {
            string text;
            ScriptKind kind;
            ParsedFile? parsed = _old?.ParsedFiles.GetValueOrDefault(opts.PathKey);
            bool isOpen = fs.Overlays.TryGetValue(opts.PathKey, out Overlay? overlay);
            if (isOpen)
            {
                (text, kind) = (overlay!.Content, overlay.Kind);
            }
            else if (parsed is not null && parsed.IsFromDisk && IsUnchanged(opts))
            {
                (text, kind) = (parsed.Text, parsed.Kind);
            }
            else
            {
                bool isLib = Bundled.BundledUtil.IsBundled(opts.FileName.AsString());
                (RootedFilePath, bool, bool) libKey = (opts.FileName, opts.ExternalModuleIndicatorOptions.JSX, opts.ExternalModuleIndicatorOptions.Force);
                if (isLib && s_libFiles.TryGetValue(libKey, out SourceFile? lib)) return lib;
                (text, bool ok) = fs.ReadFile(opts.FileName);
                if (!ok) return null;
                if (isLib) return s_libFiles.GetOrAdd(libKey, ParserUtil.ParseSourceFile(opts, text, ScriptKind.TS));
                kind = CoreUtil.GetScriptKindFromFileName(opts.FileName);
            }
            if (parsed is null || parsed.Kind != kind || !parsed.Options.Equals(opts) || parsed.Text != text)
            {
                parsed = new ParsedFile(opts, kind, text, !isOpen, ParserUtil.ParseSourceFile(opts, text, kind));
            }
            else if (parsed.IsFromDisk == isOpen) parsed = parsed with { IsFromDisk = !isOpen };
            ParsedFiles[opts.PathKey] = parsed;
            return parsed.File;
        }

        public (SourceFiles files, Exception? err) GetContentMappedSourceFiles(SourceFileParseOptions parseOptions, Mapper mapper) => (default, ContentMapperUtil.ErrProjectUnavailable);

        public ContentMapping.Project? ContentMapperProject() => null;

        public ParsedCommandLine? GetResolvedProjectReference(RootedFilePath fileName, PathKey path) => configs.Get(fileName);
    }
}
