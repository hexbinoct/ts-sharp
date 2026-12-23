using System;
using System.Collections.Generic;
using System.Linq;
using TsSharp.Compiling;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.Tests.LanguageServices.AutoImport;

/// <summary>
/// What the tests of the registry need of Go's <c>project.Session</c>: open files, one project per tsconfig.json with an
/// open file, and an update of the registry after the changes as at the end of <c>(*Snapshot).Clone</c>.
/// Simpler than Go: a project has the file if it is in its program; a created or deleted file reloads a project
/// only if it changes the files of its tsconfig or deletes one of its program.
/// </summary>
internal sealed class AutoImportTestSession
{
    private sealed record TestProjectID(string Name) : ProjectID
    {
        public string String() => Name;
    }

    private sealed class Project
    {
        public required TestProjectID ID;
        public required RootedFilePath? Config;
        public ParsedCommandLine CommandLine = null!;
        public Program Program = null!;
    }

    private readonly RootedDirectoryPath _currentDirectory;
    private readonly SingleProjectSession.OverlayFS _fs;
    private readonly Dictionary<string, Project> _projects = [];
    private UserPreferences _preferences = UserPreferences.Default;
    private RegistryChange _change = new();

    public AutoImportTestSession(IEnumerable<KeyValuePair<string, object>> files, string currentDirectory = "/")
        : this(VfsTestUtil.FromMap(files, CaseSensitivity.CaseSensitive), currentDirectory)
    {
    }

    public AutoImportTestSession(IFS disk, string currentDirectory = "/")
    {
        Disk = Bundled.BundledUtil.WrapFS(disk);
        _fs = new SingleProjectSession.OverlayFS(Disk);
        _currentDirectory = TsPathUtil.RootedDirectoryPathFromNormalized(currentDirectory);
        Registry = new Registry(CaseSensitivity.CaseSensitive, _preferences);
    }

    public static MapFile Symlink(string target) => MapFS.Symlink(target);

    public IFS Disk { get; }

    public Registry Registry { get; private set; }

    public static DocumentUri Uri(string path) => (DocumentUri)("file://" + path);

    public static PathKey Key(DocumentUri uri) => CaseSensitivity.CaseSensitive.PathKey(uri.FileName().AsPath());

    public CacheStats Stats() => Registry.GetCacheStats();

    // ---- changes (as in Go, only opening a file and new preferences take effect at once) ---------------------------

    public void DidOpenFile(DocumentUri uri, string text)
    {
        if (!uri.FileName().IsDynamic())
        {
            var known = _projects.Values.Select(p => p.Program.GetSourceFileByPath(Key(uri))).FirstOrDefault(file => file is not null);
            if (known is null) _change.Created.Add(uri);
            else if (known.OriginalText() != text) _change.Changed.Add(uri);
        }
        SetOverlay(uri, text);
        Update(null);
    }

    public void DidChangeFile(DocumentUri uri, string text)
    {
        SetOverlay(uri, text);
        _change.Changed.Add(uri);
    }

    public void DidCloseFile(DocumentUri uri)
    {
        _fs.Overlays.Remove(Key(uri), out var overlay);
        if (uri.FileName().IsDynamic()) return;
        var (text, ok) = Disk.ReadFile(uri.FileName());
        if (!ok) _change.Deleted.Add(uri);
        else if (text != overlay!.Content) _change.Changed.Add(uri);
    }

    public void DidChangeWatchedFiles(params (FileChangeType type, DocumentUri uri)[] changes)
    {
        foreach (var (type, uri) in changes)
        {
            (type == FileChangeType.Created ? _change.Created : type == FileChangeType.Deleted ? _change.Deleted : _change.Changed).Add(uri);
        }
    }

    public void Configure(UserPreferences preferences)
    {
        _change.UserPreferences = _preferences = preferences;
        Update(null);
    }

    private void SetOverlay(DocumentUri uri, string text) =>
        _fs.Overlays[Key(uri)] = new SingleProjectSession.Overlay(uri.FileName(), text, uri.FileName().IsDynamic() ? ScriptKind.TS : CoreUtil.GetScriptKindFromFileName(uri.FileName()));

    // ---- requests --------------------------------------------------------------------------------------------------

    public void GetLanguageService(DocumentUri uri) => Update(null);

    public void GetLanguageServiceWithAutoImports(DocumentUri uri) => Update(uri);

    public ProjectID GetDefaultProjectID(DocumentUri uri) => DefaultProject(uri.FileName()).ID;

    public Program GetProgram(DocumentUri uri) => DefaultProject(uri.FileName()).Program;

    private void Update(DocumentUri? autoImports)
    {
        foreach (var project in _projects.Values.ToArray()) UpdateProject(project);

        var used = new HashSet<string>();
        foreach (var overlay in _fs.Overlays.Values) used.Add(DefaultProject(overlay.FileName()).ID.Name);
        if (used.Count > 0)
        {
            foreach (string name in _projects.Keys.Where(name => !used.Contains(name)).ToArray()) _projects.Remove(name);
        }

        var change = _change;
        _change = new RegistryChange();
        foreach (var (key, overlay) in _fs.Overlays) change.OpenFiles.Add(key, overlay.FileName());
        if (autoImports is { } uri)
        {
            change.RequestedFile = Key(uri);
            change.RequestedFileName = uri.FileName();
        }
        var host = new AutoImportRegistryCloneHost(_fs,
            path => _fs.Overlays.TryGetValue(path, out var overlay) && FindProject(overlay.FileName()) is { } project ? (project.ID, project.Program) : (null!, null!),
            id => _projects.GetValueOrDefault(id.String())?.Program!);
        (Registry, var err) = Registry.Clone(Context.Background, change, host, _currentDirectory, null);
        if (err is not null) throw err;
    }

    private void UpdateProject(Project project)
    {
        var changed = (_change.Changed.Keys() ?? []).Where(uri => project.Program.GetSourceFileByPath(Key(uri)) is not null).ToArray();
        bool isReload = (_change.Deleted.Keys() ?? []).Any(uri => project.Program.SourceFiles().Any(file => Key(uri).ContainsPath(file.PathKey())));
        if (project.Config is null || _change.Created.Len() > 0 || _change.Deleted.Len() > 0)
        {
            var commandLine = ParseConfig(project.Config);
            isReload |= !commandLine.FileNames().SequenceEqual(project.CommandLine.FileNames());
            if (isReload) project.CommandLine = commandLine;
        }
        if (isReload || changed.Length > 1) CreateProgram(project);
        else if (changed.Length == 1)
        {
            var old = project.Program;
            (project.Program, _, bool isReused, var err) = old.UpdateProgram(Context.Background, Key(changed[0]), NewHost(), null, null);
            if (err is not null) throw err;
            project.Program.BindSourceFiles();
            if (!isReused) _change.RebuiltPrograms[project.ID] = !old.HasSameFileNames(project.Program);
        }
    }

    private void CreateProgram(Project project)
    {
        var old = project.Program;
        (project.Program, var err) = CompilerUtil.NewProgram(Context.Background, new ProgramOptions
        {
            Host = NewHost(),
            Config = project.CommandLine,
            UseSourceOfProjectReference = true,
        });
        if (err is not null) throw err;
        project.Program.BindSourceFiles();
        _change.RebuiltPrograms[project.ID] = old is null || !old.HasSameFileNames(project.Program);
    }

    private CompilerHost NewHost() => CompilerUtil.NewCompilerHost(_fs, Bundled.BundledUtil.LibDirectoryPath(), null, null, null);

    private Project DefaultProject(RootedFilePath fileName) => FindProject(fileName) ?? throw new InvalidOperationException("no project for " + fileName.AsString());

    /// <summary>The project of the nearest tsconfig.json whose program has the file, or the inferred project.</summary>
    private Project? FindProject(RootedFilePath fileName)
    {
        if (!fileName.IsDynamic())
        {
            for (string directory = TsPathUtil.GetDirectoryPath(fileName.AsString()); ; directory = TsPathUtil.GetDirectoryPath(directory))
            {
                var config = TsPathUtil.RootedFilePathFromNormalized(TsPathUtil.CombinePaths(directory, "tsconfig.json"));
                if (_fs.FileExists(config) && Open(config) is { } project && project.Program.GetSourceFile(fileName) is not null) return project;
                if (directory == TsPathUtil.GetDirectoryPath(directory)) break;
            }
        }
        return Open(null);
    }

    private Project Open(RootedFilePath? config)
    {
        string name = config?.AsString() ?? "inferred";
        if (_projects.TryGetValue(name, out var project)) return project;
        project = new Project { ID = new TestProjectID(name), Config = config, CommandLine = ParseConfig(config) };
        CreateProgram(project);
        _projects.Add(name, project);
        return project;
    }

    private ParsedCommandLine ParseConfig(RootedFilePath? config)
    {
        if (config is null)
        {
            var options = new CompilerOptions { AllowJs = Tristate.TSTrue, Module = ModuleKind.ESNext, Target = ScriptTarget.LatestStandard, AllowNonTsExtensions = Tristate.TSTrue };
            var files = _fs.Overlays.Values.Select(overlay => overlay.FileName()).ToArray();
            return TsOptionsUtil.NewParsedCommandLine(options, files, null, _currentDirectory, CaseSensitivity.CaseSensitive);
        }
        var (commandLine, _) = TsOptionsUtil.GetParsedCommandLineOfConfigFile(config.Value, null, null, TsOptionsUtil.NewDefaultParseConfigHost(_fs), null);
        return commandLine!;
    }
}
