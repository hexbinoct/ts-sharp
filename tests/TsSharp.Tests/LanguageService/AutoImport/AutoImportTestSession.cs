using System;
using System.Collections.Generic;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.Projects;
using TsSharp.Tests.Projects;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.Tests.LanguageServices.AutoImport;

/// <summary>A session, as the tests of the registry talk to it.</summary>
internal sealed class AutoImportTestSession(IFS disk, string currentDirectory = "/", Spawner? spawner = null) : IDisposable
{
    private readonly Session _session = ProjectTestUtil.NewSession(Bundled.BundledUtil.WrapFS(disk), currentDirectory, spawner: spawner);
    private int _version = 1;

    public AutoImportTestSession(IEnumerable<KeyValuePair<string, object>> files, string currentDirectory = "/")
        : this(VfsTestUtil.FromMap(files, CaseSensitivity.CaseSensitive), currentDirectory)
    {
    }

    public static MapFile Symlink(string target) => MapFS.Symlink(target);

    public IFS Disk => disk;

    public Registry Registry => _session.Snapshot().AutoImportRegistry()!;

    public static DocumentUri Uri(string path) => (DocumentUri)("file://" + path);

    public static PathKey Key(DocumentUri uri) => CaseSensitivity.CaseSensitive.PathKey(uri.FileName().AsPath());

    public CacheStats Stats() => Registry.GetCacheStats();

    public void DidOpenFile(DocumentUri uri, string text) =>
        _session.DidOpenFile(Context.Background, uri, 1, text, uri.FileName().AsString().EndsWith(".js", StringComparison.Ordinal) ? LanguageKind.JavaScript : LanguageKind.TypeScript);

    public void DidChangeFile(DocumentUri uri, string text) => _session.DidChangeFile(uri, ++_version, [new TextDocumentContentChangeWholeDocument { Text = text }]);

    public void DidCloseFile(DocumentUri uri) => _session.DidCloseFile(uri);

    public void DidChangeWatchedFiles(params (FileChangeType type, DocumentUri uri)[] changes) =>
        _session.DidChangeWatchedFiles(Array.ConvertAll(changes, static change => new FileEvent { Type = change.type, Uri = change.uri }));

    public void Configure(UserPreferences preferences) => _session.Configure(preferences);

    public void GetLanguageService(DocumentUri uri) => _session.GetLanguageService(Context.Background, uri);

    public void GetLanguageServiceWithAutoImports(DocumentUri uri) => _session.GetCurrentLanguageServiceWithAutoImports(Context.Background, uri);

    public ProjectID GetDefaultProjectID(DocumentUri uri) => _session.Snapshot().GetDefaultProject(uri)!.ID();

    public Program GetProgram(DocumentUri uri) => _session.Snapshot().GetDefaultProject(uri)!.Program!;

    public void Dispose() => _session.Close();
}
