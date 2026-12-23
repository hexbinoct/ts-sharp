using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using TsSharp.Core;
using TsSharp.JsonRpc;
using TsSharp.LanguageServices;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp;
using TsSharp.Lsp.LsProto;
using TsSharp.TsPath;
using TsSharp.Vfs.VfsTest;
using Xunit;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Program = TsSharp.Compiling.Program;
using ResponseMessage = TsSharp.Lsp.LsProto.ResponseMessage;
using WorkspaceFolder = TsSharp.LanguageServices.WorkspaceFolder;

namespace TsSharp.Tests.LanguageServices;

/// <summary>Ported from tsc/internal/ls/findallreferences_test.go and file_rename_test.go, and tests of the search of several projects.</summary>
public sealed class ReferencesTests
{
    /// <summary>
    /// The search for implementations is a breadth-first worklist: each of the K implementations of an interface member finds all
    /// K implementations again. What it keeps must grow with K, not with K * K.
    /// </summary>
    [Fact]
    public void ImplementationsWorklistDoesNotBlowUp()
    {
        const int k = 40;
        var (smallRefs, smallGroups) = measure(k);
        var (largeRefs, largeGroups) = measure(2 * k);
        Assert.True(smallRefs >= k);
        Assert.True(largeRefs <= smallRefs * 3, $"references: K={k} -> {smallRefs}, K={2 * k} -> {largeRefs}");
        Assert.True(largeGroups <= smallGroups * 3, $"groups: K={k} -> {smallGroups}, K={2 * k} -> {largeGroups}");

        static (int refs, int groups) measure(int k)
        {
            var b = new StringBuilder("interface I { m(): void; }\n");
            for (int i = 0; i < k; i++)
            {
                b.Append("const a").Append(i).Append(": I = { m() {} };\n");
            }
            b.Append("declare const i: I;\ni.m();\n");
            var l = LanguageServiceTests.create(new CompilerOptions(), null, "/repro.ts", b.ToString());
            var (data, ok) = l.provideSymbolsAndEntries(Context.Background, (DocumentUri)"file:///repro.ts", new Position((uint)k + 2, 2), false /*isRename*/, true /*implementations*/);
            Assert.True(ok);
            int refs = 0;
            foreach (var se in data.SymbolsAndEntries)
            {
                refs += se.references.Count;
            }
            return (refs, data.SymbolsAndEntries.Count);
        }
    }

    [Theory]
    [InlineData("/project/index.ts", "/project")]
    [InlineData("/index.ts", "")]
    [InlineData("c:/index.ts", "c:/")]
    [InlineData("^/index.ts", "")]
    public void TryRemoveIndexFileName(string fileName, string expected) =>
        Assert.Equal(expected, tryRemoveIndexFileName((RootedFilePath)fileName).AsString());

    /// <summary>A case-insensitive descendant update does not depend on the lengths of differently-cased paths.</summary>
    [Fact]
    public void PathUpdaterCaseFoldingShrinksOldPath()
    {
        var updater = new pathUpdater(((RootedFilePath)"/a/\u212A\u212A\u212A\u212A").AsPath(), ((RootedFilePath)"/a/new").AsPath(), CaseSensitivity.CaseInsensitive);
        Assert.Equal(((RootedFilePath)"/a/new/x.ts", true), updater.Update((RootedFilePath)"/a/kkkk/x.ts"));
    }

    [Fact]
    public void ContainingWorkspaceFolderCaseFolding()
    {
        WorkspaceFolder[] workspaceFolders = [new((RootedDirectoryPath)"/repo/KKKK", "outer"), new((RootedDirectoryPath)"/repo/kkkk/sub", "inner")];
        Assert.Equal("inner", getContainingWorkspaceFolder((RootedDirectoryPath)"/repo/kkkk/sub/src", workspaceFolders, CaseSensitivity.CaseInsensitive)?.Name);
    }

    private sealed class FakeProject(string id, params string[] namesAndTexts) : Project
    {
        public readonly LanguageService LanguageService = LanguageServiceTests.create(new CompilerOptions(), null, namesAndTexts);
        public int Searches;

        public string Id() => id;

        public Program GetProgram() => LanguageService.GetProgram();

        public bool HasFile(RootedFilePath fileName) => GetProgram().GetSourceFile(fileName) != null;
    }

    /// <summary>The first project gets the request, <paramref name="projects"/> are all loaded ones, <paramref name="ancestors"/> load on demand.</summary>
    private sealed class FakeOrchestrator(FakeProject[] projects, FakeProject[] ancestors) : CrossProjectOrchestrator
    {
        public readonly List<string> RequestedTrees = [];
        public Func<FakeProject, Exception?>? Failure;

        public Project GetDefaultProject() => projects[0];

        public Project[] GetAllProjectsForInitialRequest() => projects;

        public LanguageService? GetLanguageServiceForProjectWithFile(Context ctx, Project project, DocumentUri uri)
        {
            var fake = (FakeProject)project;
            Interlocked.Increment(ref fake.Searches);
            return Failure?.Invoke(fake) is { } failure ? throw failure : fake.HasFile(uri.FileName()) ? fake.LanguageService : null;
        }

        public (Project[] projects, Exception? err) GetProjectsForFile(Context ctx, DocumentUri uri) => ([], null);

        public IEnumerable<Project> GetProjectsLoadingProjectTree(Context ctx, IReadOnlySet<PathKey> requestedProjectTrees)
        {
            foreach (var tree in requestedProjectTrees)
            {
                RequestedTrees.Add(tree.ToString());
            }
            foreach (var project in projects)
            {
                yield return project;
            }
            foreach (var project in ancestors)
            {
                yield return project;
            }
        }
    }

    private const string shared = "export function shared() {}";

    private static string useOf(string name) => $"import {{ shared }} from './shared'; shared(); // {name}";

    private static (string[] files, Exception? err) referencesOfShared(Context ctx, FakeProject defaultProject, FakeOrchestrator orchestrator)
    {
        var (result, err) = defaultProject.LanguageService.ProvideReferences(ctx, new ReferenceParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = (DocumentUri)"file:///shared.ts" },
            Position = new Position(0, 17),
            Context = new ReferenceContext { IncludeDeclaration = true },
        }, orchestrator);
        return (Array.ConvertAll(result.Locations ?? [], static location => $"{location.Uri}:{location.Range.Start.Character}"), err);
    }

    [Fact]
    public void ReferencesOfSeveralProjectsHaveTheOrderOfTheProjects()
    {
        // Only the exported function of the default project makes the search look at projects that are not loaded yet.
        FakeProject[] projects = new FakeProject[12];
        for (int i = 0; i < projects.Length; i++)
        {
            projects[i] = new FakeProject($"/p{i}/tsconfig.json", "/shared.ts", shared, $"/use{i}.ts", useOf($"p{i}"));
        }
        FakeProject[] ancestors = [new("/z/tsconfig.json", "/shared.ts", shared, "/z.ts", useOf("z")), new("/y/tsconfig.json", "/shared.ts", shared, "/y.ts", useOf("y")), new("/other/tsconfig.json", "/other.ts", "")];
        var orchestrator = new FakeOrchestrator(projects, ancestors);
        var (files, err) = referencesOfShared(Context.Background, projects[0], orchestrator);
        Assert.Null(err);

        List<string> expected = ["file:///shared.ts:16"];
        for (int i = 0; i < projects.Length; i++)
        {
            expected.AddRange([$"file:///use{i}.ts:9", $"file:///use{i}.ts:35"]);
        }
        expected.AddRange(["file:///y.ts:9", "file:///y.ts:35", "file:///z.ts:9", "file:///z.ts:35"]);
        Assert.Equal(expected, files);

        Assert.Equal(0, projects[0].Searches);
        Assert.Equal(1, projects[1].Searches);
        Assert.Equal(1, ancestors[0].Searches);
        Assert.Equal(0, ancestors[2].Searches); // It does not have the file.
        Assert.Contains("/p11/tsconfig.json", orchestrator.RequestedTrees);
    }

    [Fact]
    public void ExceptionsOfASearchReachTheRequest()
    {
        FakeProject[] projects = [new("/a", "/shared.ts", shared), new("/b", "/shared.ts", shared), new("/c", "/shared.ts", shared)];
        var one = new FakeOrchestrator(projects, []) { Failure = static project => project.Id() == "/b" ? new FormatException("b") : null };
        Assert.Equal("b", Assert.Throws<FormatException>(() => referencesOfShared(Context.Background, projects[0], one)).Message);

        var two = new FakeOrchestrator(projects, []) { Failure = static project => new FormatException(project.Id()) };
        Assert.Equal(2, Assert.Throws<AggregateException>(() => referencesOfShared(Context.Background, projects[0], two)).InnerExceptions.Count);
    }

    private static ResponseMessage send<TParams, TResult>(RequestInfo<TParams, TResult> info, TParams @params, ClientCapabilities? capabilities = null)
        where TParams : ILspValue<TParams> where TResult : ILspValue<TResult>
    {
        var fs = VfsTestUtil.FromMap(new Dictionary<string, string> { ["/lib/a.ts"] = shared, ["/b.ts"] = "import { shared } from './lib/a'; // './lib/a'" }, CaseSensitivity.CaseSensitive);
        using var session = new SingleProjectSession((RootedDirectoryPath)"/", fs, PositionEncodingKind.UTF16, new CompilerOptions { NoLib = Tristate.TSTrue });
        session.Configure(UserPreferences.Default with { AllowRenameOfImportPath = Tristate.TSTrue });
        foreach (string name in (ReadOnlySpan<string>)["/lib/a.ts", "/b.ts"])
        {
            session.DidOpen(new DidOpenTextDocumentParams
            {
                TextDocument = new TextDocumentItem { Uri = (DocumentUri)("file://" + name), LanguageId = LanguageKind.TypeScript, Text = fs.ReadFile((RootedFilePath)name).contents },
            });
        }
        var (request, err) = Message.Unmarshal(LspJson.Marshal(info.NewRequestMessage(JsonRpcUtil.NewIDInt(1), @params).Message()));
        Assert.Null(err);
        var ctx = LsProtoUtil.WithClientCapabilities(Context.Background, (capabilities ?? new ClientCapabilities()).Resolve());
        return RequestHandlers.Find(info.Method)!(session, ctx, request!.AsRequest());
    }

    [Fact]
    public void AFileWithoutProjectIsAnError()
    {
        var response = send(Methods.TextDocumentReferencesInfo, new ReferenceParams { TextDocument = new TextDocumentIdentifier { Uri = (DocumentUri)"file:///missing.ts" } });
        Assert.Equal("no project found for URI file:///missing.ts", response.Error?.Message);

        var lens = send(Methods.CodeLensResolveInfo, new CodeLens { Data = new CodeLensData { Kind = CodeLensKind.References, Uri = (DocumentUri)"file:///missing.ts" } });
        Assert.Equal(LspErrorCode.ContentModified.Code, lens.Error?.Code);
    }

    /// <summary>A rename at an import path renames the file. The edits of the imports are in the result if the client does not ask for them itself.</summary>
    [Fact]
    public void RenameOfAnImportPathRenamesTheFile()
    {
        var @params = new RenameParams { TextDocument = new TextDocumentIdentifier { Uri = (DocumentUri)"file:///b.ts" }, Position = new Position(0, 31), NewName = "c" };
        var documentChanges = new WorkspaceEditClientCapabilities { DocumentChanges = true, ResourceOperations = [ResourceOperationKind.Rename] };

        var response = send(Methods.TextDocumentRenameInfo, @params, new ClientCapabilities { Workspace = new WorkspaceClientCapabilities { WorkspaceEdit = documentChanges } });
        var changes = Assert.IsType<WorkspaceEditOrNull>(response.Result).WorkspaceEdit!.DocumentChanges!;
        Assert.Equal(2, changes.Length);
        Assert.Equal("./lib/c", Assert.Single(changes[0].TextDocumentEdit!.Edits).TextEdit!.NewText);
        Assert.Equal("file:///lib/c.ts", changes[1].RenameFile!.NewUri.ToString());

        response = send(Methods.TextDocumentRenameInfo, @params, new ClientCapabilities
        {
            Workspace = new WorkspaceClientCapabilities { WorkspaceEdit = documentChanges, FileOperations = new FileOperationClientCapabilities { WillRename = true } },
        });
        changes = Assert.IsType<WorkspaceEditOrNull>(response.Result).WorkspaceEdit!.DocumentChanges!;
        Assert.Equal("file:///lib/a.ts", Assert.Single(changes).RenameFile!.OldUri.ToString());
    }
}
