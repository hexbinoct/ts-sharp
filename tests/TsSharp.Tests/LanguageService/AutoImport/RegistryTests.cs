// Ported from TypeScript v7.1.2: tsc/internal/ls/autoimport/registry_test.go and
// tsc/internal/testutil/autoimporttestutil/fixtures.go
using System.Collections.Generic;
using System.Linq;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.LanguageServices.LsUtil;
using TsSharp.Lsp.LsProto;
using TsSharp.TestUtil.ContentMapperTest;
using TsSharp.TsPath;
using TsSharp.Vfs.VfsTest;
using Xunit;
using static TsSharp.Tests.LanguageServices.AutoImport.AutoImportTestSession;

namespace TsSharp.Tests.LanguageServices.AutoImport;

public sealed class RegistryTests
{
    private const string Root = "/home/src/autoimport-lifecycle";
    private const string Config = """{ "compilerOptions": { "module": "esnext", "target": "esnext", "strict": true, "allowJs": true, "checkJs": true } }""";

    // ---- fixtures --------------------------------------------------------------------------------------------------

    private static void AddPackages(Dictionary<string, object> files, string directory, params string[] names)
    {
        foreach (string name in names)
        {
            files[$"{directory}/node_modules/{name}/package.json"] = $$"""{"name":"{{name}}","types":"index.d.ts"}""";
            files[$"{directory}/node_modules/{name}/index.d.ts"] = $"export declare const {name.Replace('-', '_')}_value: number;\n";
        }
    }

    private static string PackageJson(string name, params string[] dependencies) =>
        $$"""{ "name": "{{name}}", "dependencies": { {{string.Join(", ", dependencies.Select(d => $"\"{d}\": \"*\""))}} } }""";

    private static string FileText(int i) => $"export const localExport1_{i} = {i};\n";

    /// <summary>One project with <c>file1.ts</c>, ..., and one package <c>pkg1</c>.</summary>
    private static AutoImportTestSession Lifecycle(int fileCount)
    {
        var files = new Dictionary<string, object> { [Root + "/tsconfig.json"] = Config, [Root + "/package.json"] = PackageJson("local-project-2", "pkg1") };
        for (int i = 1; i <= fileCount; i++) files[$"{Root}/file{i}.ts"] = FileText(i);
        AddPackages(files, Root, "pkg1");
        return new AutoImportTestSession(files);
    }

    private static readonly DocumentUri s_file1 = Uri(Root + "/file1.ts");
    private static readonly DocumentUri s_file2 = Uri(Root + "/file2.ts");

    private static AutoImportTestSession PreparedLifecycle()
    {
        var session = Lifecycle(1);
        session.DidOpenFile(s_file1, FileText(1));
        session.GetLanguageServiceWithAutoImports(s_file1);
        return session;
    }

    private static UserPreferences WithModuleExports(UserPreferences preferences) => preferences with
    {
        CompletionPreferences = preferences.CompletionPreferences with
        {
            IncludeCompletionsForModuleExports = Tristate.TSTrue,
            IncludeCompletionsForImportStatements = Tristate.TSTrue,
        },
    };

    private static bool IsPrepared(AutoImportTestSession session, DocumentUri uri, UserPreferences preferences) =>
        session.Registry.IsPreparedForImportingFile(uri.FileName(), session.GetDefaultProjectID(uri), preferences);

    private static BucketStats ProjectBucket(AutoImportTestSession session) => Assert.Single(session.Stats().ProjectBuckets);

    private static BucketStats NodeModulesBucket(AutoImportTestSession session) => Assert.Single(session.Stats().NodeModulesBuckets);

    private static string[] DependencyNames(AutoImportTestSession session) => [.. (NodeModulesBucket(session).DependencyNames.Keys() ?? []).Order()];

    // ---- TestRegistryLifecycle ---------------------------------------------------------------------------------------

    [Fact]
    public void BuildsProjectAndNodeModulesBuckets()
    {
        using var session = Lifecycle(1);
        session.DidOpenFile(s_file1, FileText(1));
        Assert.True(ProjectBucket(session).State.Dirty());
        Assert.Equal(0, ProjectBucket(session).FileCount);
        Assert.True(NodeModulesBucket(session).State.Dirty());
        Assert.Equal(0, NodeModulesBucket(session).FileCount);

        session.GetLanguageServiceWithAutoImports(s_file1);
        Assert.False(ProjectBucket(session).State.Dirty());
        Assert.True(ProjectBucket(session).ExportCount > 0);
        Assert.False(NodeModulesBucket(session).State.Dirty());
        Assert.True(NodeModulesBucket(session).ExportCount > 0);
    }

    [Fact]
    public void BucketDoesNotRebuildOnSameFileChange()
    {
        using var session = Lifecycle(2);
        session.DidOpenFile(s_file1, FileText(1));
        session.DidOpenFile(s_file2, FileText(2));
        session.GetLanguageServiceWithAutoImports(s_file1);

        session.DidChangeFile(s_file1, FileText(1) + "// change\n");
        session.GetLanguageService(s_file1);
        Assert.True(ProjectBucket(session).State.Dirty());
        Assert.Equal(Key(s_file1), ProjectBucket(session).State.DirtyFile());
        Assert.False(NodeModulesBucket(session).State.Dirty());
        Assert.True(NodeModulesBucket(session).State.DirtyFile().IsEmpty);

        // Bucket should not recompute when requesting same file changed
        session.GetLanguageServiceWithAutoImports(s_file1);
        Assert.True(ProjectBucket(session).State.Dirty());
        Assert.Equal(Key(s_file1), ProjectBucket(session).State.DirtyFile());

        // Bucket should recompute when other file has changed
        session.DidChangeFile(s_file2, "// new content");
        session.GetLanguageServiceWithAutoImports(s_file1);
        Assert.False(ProjectBucket(session).State.Dirty());
    }

    [Fact]
    public void BucketUpdatesOnSameFileChangeWhenNewFilesAddedToTheProgram()
    {
        const string root = "/home/src/explicit-files-project";
        using var session = new AutoImportTestSession(new Dictionary<string, object>
        {
            [root + "/tsconfig.json"] = """{ "compilerOptions": { "module": "esnext", "target": "esnext", "strict": true }, "files": ["index.ts"] }""",
            [root + "/index.ts"] = "",
            [root + "/utils.ts"] = "export const foo = 1;\nexport const bar = 2;",
        });
        var index = Uri(root + "/index.ts");
        session.DidOpenFile(index, "");
        session.GetLanguageServiceWithAutoImports(index);
        Assert.Equal(1, ProjectBucket(session).FileCount);

        // Bucket should be rebuilt because new files were added
        session.DidChangeFile(index, """import { foo } from "./utils";""");
        session.GetLanguageServiceWithAutoImports(index);
        Assert.Equal(2, ProjectBucket(session).FileCount);
    }

    [Fact]
    public void PackageJsonDependencyChangesInvalidateNodeModulesBuckets()
    {
        using var session = PreparedLifecycle();
        Assert.False(NodeModulesBucket(session).State.Dirty());
        var packageJson = Uri(Root + "/package.json");

        Assert.Null(session.Disk.WriteFile(packageJson.FileName(), PackageJson("local-project-stable", "pkg1")));
        session.DidChangeWatchedFiles((FileChangeType.Changed, packageJson));
        session.GetLanguageService(s_file1);
        Assert.False(NodeModulesBucket(session).State.Dirty());

        Assert.Null(session.Disk.WriteFile(packageJson.FileName(), PackageJson("local-project-stable", "pkg1", "newpkg")));
        session.DidChangeWatchedFiles((FileChangeType.Changed, packageJson));
        session.GetLanguageServiceWithAutoImports(s_file1);
        Assert.Contains("newpkg", DependencyNames(session));
    }

    private static Dictionary<string, object> Monorepo(string root, string[] packages, string[] dependencies)
    {
        var files = new Dictionary<string, object>
        {
            [root + "/tsconfig.json"] = """{ "compilerOptions": { "module": "esnext", "target": "esnext", "strict": true, "baseUrl": ".", "allowJs": true, "checkJs": true } }""",
            [root + "/package.json"] = PackageJson("monorepo", dependencies),
        };
        AddPackages(files, root, packages);
        return files;
    }

    [Fact]
    public void NodeModulesBucketsGetDeletedWhenNoOpenFilesCanReferenceThem()
    {
        const string root = "/home/src/autoimport-monorepo";
        var files = Monorepo(root, ["pkg-root"], ["pkg-root"]);
        foreach (string name in (string[])["a", "b"])
        {
            string directory = $"{root}/packages/package-{name}";
            files[directory + "/tsconfig.json"] = Config;
            files[directory + "/file1.ts"] = FileText(1);
            files[directory + "/package.json"] = PackageJson("package-" + name, "pkg-root", "pkg-" + name);
            AddPackages(files, directory, "pkg-" + name);
        }
        using var session = new AutoImportTestSession(files);
        var (a, b) = (Uri(root + "/packages/package-a/file1.ts"), Uri(root + "/packages/package-b/file1.ts"));

        session.DidOpenFile(a, FileText(1));
        session.GetLanguageServiceWithAutoImports(a);
        session.DidOpenFile(b, FileText(1));
        session.GetLanguageServiceWithAutoImports(b);
        Assert.Equal(3, session.Stats().NodeModulesBuckets.Count);
        Assert.Equal(2, session.Stats().ProjectBuckets.Count);

        session.DidCloseFile(a);
        session.GetLanguageServiceWithAutoImports(b);
        Assert.Equal(2, session.Stats().NodeModulesBuckets.Count);
        Assert.Single(session.Stats().ProjectBuckets);
    }

    [Fact]
    public void DeletingNodeModulesLeavesTheRegistryPreparedForImporting()
    {
        using var session = PreparedLifecycle();
        var preferences = WithModuleExports(UserPreferences.Default);
        Assert.True(IsPrepared(session, s_file1, preferences));
        NodeModulesBucket(session);

        var nodeModules = Uri(Root + "/node_modules");
        Assert.Null(session.Disk.Remove(nodeModules.FileName().AsPath()));
        session.DidChangeWatchedFiles((FileChangeType.Deleted, nodeModules));
        session.GetLanguageServiceWithAutoImports(s_file1);

        Assert.True(IsPrepared(session, s_file1, preferences));
        // The node_modules bucket should be removed entirely, not left behind as an empty bucket.
        Assert.Empty(session.Stats().NodeModulesBuckets);
    }

    [Fact]
    public void DeletingNodeModulesAlongsideAPackageJsonChangeRemovesTheBucket()
    {
        using var session = PreparedLifecycle();
        NodeModulesBucket(session);

        var (nodeModules, packageJson) = (Uri(Root + "/node_modules"), Uri(Root + "/package.json"));
        Assert.Null(session.Disk.WriteFile(packageJson.FileName(), """{"name": "app", "dependencies": {}}"""));
        Assert.Null(session.Disk.Remove(nodeModules.FileName().AsPath()));
        session.DidChangeWatchedFiles((FileChangeType.Changed, packageJson), (FileChangeType.Deleted, nodeModules));
        session.GetLanguageServiceWithAutoImports(s_file1);

        Assert.True(IsPrepared(session, s_file1, WithModuleExports(UserPreferences.Default)));
        Assert.Empty(session.Stats().NodeModulesBuckets);
    }

    [Fact]
    public void DeletingAPackageDirectoryInsideNodeModulesInvalidatesTheBucket()
    {
        using var session = PreparedLifecycle();
        Assert.True(NodeModulesBucket(session).ExportCount > 0);

        var package = Uri(Root + "/node_modules/pkg1");
        Assert.Null(session.Disk.Remove(package.FileName().AsPath()));
        session.DidChangeWatchedFiles((FileChangeType.Deleted, package));
        session.GetLanguageServiceWithAutoImports(s_file1);
        Assert.Equal(0, NodeModulesBucket(session).ExportCount);
    }

    [Fact]
    public void NodeModulesBucketDependencySelectionChangesWithOpenFiles()
    {
        const string root = "/home/src/monorepo";
        var files = Monorepo(root, ["pkg1", "pkg2", "pkg3"], ["pkg1"]);
        files[root + "/packages/a/tsconfig.json"] = Config;
        files[root + "/packages/a/package.json"] = PackageJson("a", "pkg1", "pkg2");
        files[root + "/index.js"] = "export const monorepoIndex = 1;\n";
        files[root + "/packages/a/index.js"] = "export const pkgA = 2;\n";
        using var session = new AutoImportTestSession(files);
        var (index, a) = (Uri(root + "/index.js"), Uri(root + "/packages/a/index.js"));

        session.DidOpenFile(index, (string)files[root + "/index.js"]);
        session.GetLanguageServiceWithAutoImports(index);
        Assert.Equal(["pkg1"], DependencyNames(session));

        session.DidOpenFile(a, (string)files[root + "/packages/a/index.js"]);
        session.GetLanguageServiceWithAutoImports(a);
        Assert.Equal(["pkg1", "pkg2"], DependencyNames(session));

        session.DidCloseFile(a);
        session.GetLanguageServiceWithAutoImports(index);
        Assert.Equal(["pkg1"], DependencyNames(session));

        session.DidCloseFile(index);
        session.DidOpenFile((DocumentUri)"untitled:Untitled-1", "");
        session.GetLanguageService((DocumentUri)"untitled:Untitled-1");
        Assert.Empty(session.Stats().NodeModulesBuckets);
    }

    /// <summary>
    /// pkg-unlisted is in no package.json, but project a imports it. A request for project b, which shares the
    /// node_modules directory, must keep it in the bucket.
    /// </summary>
    [Fact]
    public void NodeModulesBucketIncludesResolvedPackagesFromAllProjects()
    {
        const string root = "/home/src/cross-project-deps";
        var files = Monorepo(root, ["pkg-listed", "pkg-unlisted"], ["pkg-listed"]);
        foreach (string name in (string[])["a", "b"])
        {
            files[$"{root}/packages/{name}/tsconfig.json"] = Config;
            files[$"{root}/packages/{name}/package.json"] = PackageJson(name, "pkg-listed");
        }
        const string textA = "import { pkg_unlisted_value } from \"pkg-unlisted\";\nexport const a = pkg_unlisted_value;\n";
        const string textB = "export const b = 1;\n";
        files[root + "/packages/a/index.ts"] = textA;
        files[root + "/packages/b/index.ts"] = textB;
        using var session = new AutoImportTestSession(files);
        var (a, b) = (Uri(root + "/packages/a/index.ts"), Uri(root + "/packages/b/index.ts"));

        session.DidOpenFile(a, textA);
        session.GetLanguageServiceWithAutoImports(a);
        session.DidOpenFile(b, textB);
        session.GetLanguageServiceWithAutoImports(b);
        Assert.Contains("pkg-listed", DependencyNames(session));
        Assert.Contains("pkg-unlisted", DependencyNames(session));
    }

    private const string ProjectBText = "export function projectBFunction(): string { return \"hello\"; }\nexport const projectBValue: number = 42;";

    /// <summary>project-a references project-b, which is also linked into its node_modules.</summary>
    private static Dictionary<string, object> SymlinkedMonorepo(string root) => new()
    {
        [root + "/packages/project-b/tsconfig.json"] = """
            {
                "compilerOptions": { "composite": true, "outDir": "./dist", "rootDir": "./src", "declaration": true, "module": "esnext", "strict": true },
                "include": ["src"]
            }
            """,
        [root + "/packages/project-b/package.json"] = """{ "name": "project-b", "version": "1.0.0", "main": "dist/index.js", "types": "dist/index.d.ts" }""",
        [root + "/packages/project-b/src/index.ts"] = ProjectBText,
        [root + "/packages/project-b/dist/index.d.ts"] = "export declare function projectBFunction(): string;\nexport declare const projectBValue: number;",
        [root + "/packages/project-a/tsconfig.json"] = """
            {
                "compilerOptions": { "module": "esnext", "strict": true, "outDir": "./dist", "rootDir": "./src" },
                "include": ["src"],
                "references": [{ "path": "../project-b" }]
            }
            """,
        [root + "/packages/project-a/package.json"] = PackageJson("project-a", "project-b", "other-pkg"),
        [root + "/packages/project-a/src/index.ts"] = "console.log(\"hello\");\n",
        [root + "/packages/project-a/node_modules/project-b"] = Symlink(root + "/packages/project-b"),
    };

    private static void AddOtherPackage(Dictionary<string, object> files, string directory)
    {
        files[directory + "/package.json"] = """{ "name": "other-pkg", "version": "1.0.0", "main": "index.js", "types": "index.d.ts" }""";
        files[directory + "/index.d.ts"] = "export declare function otherFunction(): void;\nexport declare const otherValue: string;";
    }

    /// <summary>Only the changed package is marked for the update of the bucket.</summary>
    [Fact]
    public void SymlinkedMonorepoInvalidatesOnSourceFileChange()
    {
        const string root = "/home/src/symlinked-monorepo-invalidation";
        var files = SymlinkedMonorepo(root);
        AddOtherPackage(files, root + "/packages/project-a/node_modules/other-pkg");
        using var session = new AutoImportTestSession(files);
        var (a, b) = (Uri(root + "/packages/project-a/src/index.ts"), Uri(root + "/packages/project-b/src/index.ts"));

        session.DidOpenFile(a, "console.log(\"hello\");\n");
        session.GetLanguageServiceWithAutoImports(a);
        Assert.False(NodeModulesBucket(session).State.Dirty());
        Assert.True(NodeModulesBucket(session).FileCount > 0);

        session.DidOpenFile(b, ProjectBText);
        session.DidChangeFile(b, "export const projectBValue: number = 42;");
        session.GetLanguageService(a);
        Assert.True(NodeModulesBucket(session).State.Dirty());
        Assert.Equal(["project-b"], NodeModulesBucket(session).State.DirtyPackages().Keys());

        session.GetLanguageServiceWithAutoImports(a);
        Assert.False(NodeModulesBucket(session).State.Dirty());
    }

    /// <summary>
    /// In pnpm every package in node_modules is a symlink. Only a workspace package, whose real path is outside
    /// node_modules, is updated by itself; a change in a registry package rebuilds the whole bucket.
    /// </summary>
    [Fact]
    public void PnpmStyleSymlinksOnlyGrantGranularUpdatesToWorkspacePackages()
    {
        const string root = "/home/src/pnpm-monorepo";
        const string store = root + "/packages/project-a/node_modules/.pnpm-store/other-pkg@1.0.0";
        var files = SymlinkedMonorepo(root);
        AddOtherPackage(files, store);
        files[root + "/packages/project-a/node_modules/other-pkg"] = Symlink(store);
        using var session = new AutoImportTestSession(files, root);
        var (a, b, other) = (Uri(root + "/packages/project-a/src/index.ts"), Uri(root + "/packages/project-b/src/index.ts"), Uri(store + "/index.d.ts"));

        session.DidOpenFile(a, "console.log(\"hello\");\n");
        session.GetLanguageServiceWithAutoImports(a);
        Assert.False(NodeModulesBucket(session).State.Dirty());

        session.DidOpenFile(b, ProjectBText);
        session.DidChangeFile(b, "export const projectBValue: number = 42;");
        session.GetLanguageService(a);
        Assert.True(NodeModulesBucket(session).State.Dirty());
        Assert.Equal(["project-b"], NodeModulesBucket(session).State.DirtyPackages().Keys());

        session.GetLanguageServiceWithAutoImports(a);
        Assert.False(NodeModulesBucket(session).State.Dirty());

        session.DidOpenFile(other, (string)files[store + "/index.d.ts"]);
        session.DidChangeFile(other, "export declare function otherFunction(): void;");
        session.GetLanguageService(a);
        Assert.True(NodeModulesBucket(session).State.Dirty());
        Assert.False(NodeModulesBucket(session).State.DirtyPackages().Has("other-pkg"));
    }

    [Fact]
    public void CircularWorkspaceSymlinksDoNotExcludeLocalProjectFiles()
    {
        const string a = "/home/src/circular-workspaces/packages/pkg-a";
        const string b = "/home/src/circular-workspaces/packages/pkg-b";
        const string config = """{ "compilerOptions": { "module": "esnext", "strict": true } }""";
        const string consumer = "export const usesHelper = uniqueHelperValueFromHelperA;\n";
        using var session = new AutoImportTestSession(new Dictionary<string, object>
        {
            [a + "/tsconfig.json"] = config,
            [a + "/package.json"] = PackageJson("pkg-a", "pkg-b"),
            [a + "/index.ts"] = "import { b } from \"pkg-b\";\nexport const a = b;\n",
            [a + "/consumer.ts"] = consumer,
            [a + "/helper.ts"] = "export const uniqueHelperValueFromHelperA = 1;\n",
            [b + "/tsconfig.json"] = config,
            [b + "/package.json"] = PackageJson("pkg-b", "pkg-a"),
            [b + "/index.ts"] = "import { a } from \"pkg-a\";\nexport const b = a;\n",
            [a + "/node_modules/pkg-b"] = Symlink(b),
            [b + "/node_modules/pkg-a"] = Symlink(a),
        });
        session.DidOpenFile(Uri(a + "/consumer.ts"), consumer);
        session.GetLanguageServiceWithAutoImports(Uri(a + "/consumer.ts"));
        Assert.Equal(3, ProjectBucket(session).FileCount);
    }

    [Fact]
    public void ChangedFileExcludePatternsTriggersBucketRebuild()
    {
        using var session = PreparedLifecycle();
        Assert.False(ProjectBucket(session).State.Dirty());
        Assert.False(NodeModulesBucket(session).State.Dirty());
        Assert.True(IsPrepared(session, s_file1, WithModuleExports(UserPreferences.Default)));

        var preferences = WithModuleExports(UserPreferences.Default) with { AutoImportFileExcludePatterns = ["**/node_modules/**/*.d.ts"] };
        session.Configure(preferences);
        Assert.False(IsPrepared(session, s_file1, preferences));

        session.GetLanguageServiceWithAutoImports(s_file1);
        Assert.True(IsPrepared(session, s_file1, preferences));
    }

    [Fact]
    public void DedupesPackagesThatResolveToSameRealpathAcrossAncestorNodeModulesBuckets()
    {
        const string root = "/home/src/autoimport-realpath-dedupe";
        const string shared = root + "/node_modules/shared";
        using var session = new AutoImportTestSession(new Dictionary<string, object>
        {
            [root + "/package.json"] = PackageJson("repo-root", "shared"),
            [root + "/tsconfig.json"] = """{ "compilerOptions": { "module": "esnext", "target": "esnext", "strict": true }, "include": ["apps/**/*"] }""",
            [root + "/apps/web/package.json"] = PackageJson("web", "shared"),
            [root + "/apps/web/tsconfig.json"] = """{ "compilerOptions": { "module": "esnext", "target": "esnext", "strict": true }, "include": ["src"] }""",
            [root + "/apps/web/src/index.ts"] = "export const app = 1;\n",
            [shared + "/package.json"] = """{ "name": "shared", "version": "1.0.0", "types": "index.d.ts" }""",
            [shared + "/index.d.ts"] = "export declare const sharedValue: 1;\n",
            [root + "/apps/web/node_modules/shared"] = Symlink(shared),
        });
        var index = Uri(root + "/apps/web/src/index.ts");
        session.DidOpenFile(index, "export const app = 1;\n");
        session.GetLanguageServiceWithAutoImports(index);
        Assert.Equal(2, session.Stats().NodeModulesBuckets.Count);
        Assert.Equal(1, session.Stats().UniquePackageCount);
    }

    // ---- the other tests of the file ---------------------------------------------------------------------------------

    /// <summary>
    /// A deep import resolves through some-pkg/debug/package.json, which has no name. The name of the package must not
    /// become that of the hidden directory of the store: all of it would be read (tsc issue 2780).
    /// </summary>
    [Fact]
    public void HiddenDirectoriesInNodeModules()
    {
        const string root = "/home/src/fuse-project";
        const string store = root + "/node_modules/.yarn-store";
        const string package = store + "/some-pkg-npm-1.0.0-abc123/package";
        const string text = """import { debug } from "some-pkg/debug";""";
        using var session = new AutoImportTestSession(new Dictionary<string, object>
        {
            [root + "/tsconfig.json"] = """{ "compilerOptions": { "module": "commonjs", "target": "es2020", "strict": true } }""",
            [root + "/package.json"] = PackageJson("test-project", "some-pkg", "real-package"),
            [root + "/index.ts"] = text,
            [root + "/node_modules/real-package/package.json"] = """{"name":"real-package","version":"1.0.0","types":"index.d.ts"}""",
            [root + "/node_modules/real-package/index.d.ts"] = "export declare const realExport: number;\n",
            [root + "/node_modules/some-pkg"] = Symlink(package),
            [package + "/package.json"] = """{"name":"some-pkg","version":"1.0.0","types":"index.d.ts"}""",
            [package + "/index.d.ts"] = "export declare const something: number;\n",
            [package + "/debug/package.json"] = """{"main":"./debug.js","types":"./debug.d.ts"}""",
            [package + "/debug/debug.d.ts"] = "export declare function debug(msg: string): void;\n",
            [package + "/debug/debug.js"] = "exports.debug = function(msg) { console.log(msg); };\n",
            [store + "/other-pkg-npm-2.0.0-def456/package/package.json"] = """{"name":"other-pkg","version":"1.0.0","types":"index.d.ts"}""",
            [store + "/other-pkg-npm-2.0.0-def456/package/index.d.ts"] = "export declare const other: string;\n",
        });
        session.DidOpenFile(Uri(root + "/index.ts"), text);
        session.GetLanguageServiceWithAutoImports(Uri(root + "/index.ts"));
        Assert.NotNull(NodeModulesBucket(session).DependencyNames);
        Assert.DoesNotContain(DependencyNames(session), name => name[0] == '.');
    }

    private const string SearchRoot = "/home/src/entrypoint-search";
    private const string SearchText = """import { main } from "my-pkg";""";
    private static readonly DocumentUri s_searchIndex = Uri(SearchRoot + "/index.ts");

    /// <summary>A package without "exports", with one entrypoint in package.json and four files.</summary>
    private static AutoImportTestSession EntrypointSearch() => new(new Dictionary<string, object>
    {
        [SearchRoot + "/tsconfig.json"] = """{ "compilerOptions": { "module": "commonjs", "target": "es2020" } }""",
        [SearchRoot + "/package.json"] = PackageJson("test-project", "my-pkg"),
        [SearchRoot + "/index.ts"] = SearchText,
        [SearchRoot + "/node_modules/my-pkg/package.json"] = """{"name":"my-pkg","version":"1.0.0","types":"index.d.ts"}""",
        [SearchRoot + "/node_modules/my-pkg/index.d.ts"] = "export declare const main: number;\n",
        [SearchRoot + "/node_modules/my-pkg/extra.d.ts"] = "export declare const extra: string;\n",
        [SearchRoot + "/node_modules/my-pkg/nested/deep.d.ts"] = "export declare const deep: boolean;\n",
        [SearchRoot + "/node_modules/my-pkg/nested/deeper.d.ts"] = "export declare const deeper: boolean;\n",
    });

    [Fact]
    public void EntrypointDirectorySearch_DefaultLimitsToMainEntrypoint()
    {
        using var session = EntrypointSearch();
        session.DidOpenFile(s_searchIndex, SearchText);
        session.GetLanguageServiceWithAutoImports(s_searchIndex);
        Assert.Equal(1, NodeModulesBucket(session).FileCount);
    }

    [Fact]
    public void EntrypointDirectorySearch_PreferenceEnablesAllFiles()
    {
        using var session = EntrypointSearch();
        session.Configure(UserPreferences.Default with { AutoImportEntrypointDirectorySearch = Tristate.TSTrue });
        session.DidOpenFile(s_searchIndex, SearchText);
        session.GetLanguageServiceWithAutoImports(s_searchIndex);
        Assert.Equal(4, NodeModulesBucket(session).FileCount);
    }

    [Fact]
    public void EntrypointDirectorySearch_ChangingPreferenceTriggersRebuild()
    {
        using var session = EntrypointSearch();
        session.DidOpenFile(s_searchIndex, SearchText);
        session.GetLanguageServiceWithAutoImports(s_searchIndex);
        Assert.Equal(1, NodeModulesBucket(session).FileCount);

        var preferences = UserPreferences.Default with { AutoImportEntrypointDirectorySearch = Tristate.TSTrue };
        session.Configure(preferences);
        Assert.False(IsPrepared(session, s_searchIndex, preferences));
        session.GetLanguageServiceWithAutoImports(s_searchIndex);
        Assert.Equal(4, NodeModulesBucket(session).FileCount);
    }

    [Fact]
    public void EntrypointDirectorySearch_DeepImportEnablesRecursiveSearchForThatPackage()
    {
        using var session = EntrypointSearch();
        session.DidOpenFile(s_searchIndex, SearchText);
        session.GetLanguageServiceWithAutoImports(s_searchIndex);
        Assert.Equal(1, NodeModulesBucket(session).FileCount);

        session.DidChangeFile(s_searchIndex, "import { main } from \"my-pkg\";\nimport { deep } from \"my-pkg/nested/deep\";\n");
        session.GetLanguageServiceWithAutoImports(s_searchIndex);
        Assert.Equal(4, NodeModulesBucket(session).FileCount);
    }

    /// <summary>40 packages whose types are in @types, all looked up at once.</summary>
    [Fact]
    public void UpdateIndexesConcurrentMapSafety()
    {
        const string root = "/home/src/autoimport-fallback-race";
        const int packageCount = 40;
        var files = new Dictionary<string, object>
        {
            [root + "/tsconfig.json"] = """{ "compilerOptions": { "module": "esnext", "target": "esnext", "strict": true } }""",
            [root + "/index.ts"] = "export {};\n",
        };
        for (int i = 0; i < packageCount; i++)
        {
            files[$"{root}/node_modules/pkg{i}/package.json"] = $$"""{"name":"pkg{{i}}","version":"1.0.0","main":"index.js"}""";
            files[$"{root}/node_modules/pkg{i}/index.js"] = "module.exports = {};\n";
            files[$"{root}/node_modules/@types/pkg{i}/package.json"] = $$"""{"name":"@types/pkg{{i}}","version":"1.0.0","types":"index.d.ts"}""";
            files[$"{root}/node_modules/@types/pkg{i}/index.d.ts"] = $"export declare const foo{i}: number;\n";
        }
        using var session = new AutoImportTestSession(files);
        session.DidOpenFile(Uri(root + "/index.ts"), "export {};\n");
        session.GetLanguageServiceWithAutoImports(Uri(root + "/index.ts"));
        Assert.Equal(packageCount, NodeModulesBucket(session).ExportCount);
    }

    [Fact]
    public void UnsavedExportAfterAutoImportsComputed()
    {
        const string root = "/home/src/proj";
        using var session = new AutoImportTestSession(new Dictionary<string, object>
        {
            [root + "/exporter.ts"] = "",
            [root + "/tsconfig.json"] = """{"compilerOptions":{"module":"esnext","moduleResolution":"bundler","strict":true,"noEmit":true},"include":["*.ts"]}""",
        });
        var (importer, exporter) = (Uri(root + "/importer.ts"), Uri(root + "/exporter.ts"));

        session.DidOpenFile(importer, "export {};");
        session.GetLanguageServiceWithAutoImports(importer);
        session.DidCloseFile(importer);

        session.DidOpenFile(exporter, "export function unsavedFn() {}");
        session.GetLanguageService(exporter);
        session.DidOpenFile(importer, "unsavedFn;");
        session.GetLanguageServiceWithAutoImports(importer);
        Assert.True(ProjectBucket(session).ExportCount > 0);
    }

    /// <summary>
    /// Not in Go, whose specifier cache mixes up a module and a file that augments it (see Specifiers.cs): either order of
    /// the two questions must give each its own specifier.
    /// </summary>
    [Theory]
    [InlineData("Mutators", "immer")]
    [InlineData("immer", "Mutators")]
    public void ModuleAugmentationKeepsItsOwnSpecifier(string first, string second)
    {
        const string root = "/home/src/augmentation";
        using var session = new AutoImportTestSession(new Dictionary<string, object>
        {
            [root + "/tsconfig.json"] = """{"compilerOptions":{"module":"esnext","moduleResolution":"bundler","strict":true}}""",
            [root + "/vanilla.ts"] = "export interface Mutators {}\n",
            [root + "/middleware/immer.ts"] = "export const immer = 1;\ndeclare module '../vanilla' { interface Mutators { immer: 1 } }\n",
        });
        var importer = Uri(root + "/importer.ts");
        session.DidOpenFile(importer, "export {};");
        session.GetLanguageServiceWithAutoImports(importer);

        var program = session.GetProgram(importer);
        var file = program.GetSourceFileByPath(Key(importer))!;
        var (checker, done) = program.GetTypeCheckerForFile(Context.Background, file);
        var view = AutoImportUtil.NewView(session.Registry, file, session.GetDefaultProjectID(importer), program, checker, UserPreferences.Default.ModuleSpecifierPreferences());
        foreach (string name in new[] { first, second })
        {
            string expected = name == "immer" ? "./middleware/immer" : "./vanilla";
            var exports = view.Search(name, QueryKind.ExactMatch);
            Assert.Equal(name == "immer" ? 1 : 2, exports.Count);
            Assert.All(exports, export => Assert.Equal(expected, view.GetModuleSpecifier(export, UserPreferences.Default.ModuleSpecifierPreferences()).Item1.AsString()));
        }
        done();
    }

    [Fact]
    public void ContentMappedNodeModulesFileUsesProjectBucket()
    {
        const string root = "/home/project";
        var files = new Dictionary<string, object>
        {
            [root + "/tsconfig.json"] = """
                {
                    "compilerOptions": { "module": "esnext", "moduleResolution": "bundler", "strict": true, "skipLibCheck": true },
                    "contentMappers": [ { "package": "mapper", "extensions": [".vue"] } ]
                }
                """,
            [root + "/node_modules/mapper/package.json"] = ContentMapperTestUtil.PackageJSON(ContentMapperTestUtil.ComponentMapper),
            [root + "/node_modules/profile-package/ProfileCard.vue"] = """
                <component name="ProfileCard">
                <script lang="ts">
                export const profileTitle = "Profile";
                </script>
                """,
            [root + "/node_modules/profile-package/HiddenCard.vue"] = """
                <component name="HiddenCard">
                <script lang="ts">
                export const hiddenTitle = "Hidden";
                </script>
                """,
            [root + "/node_modules/profile-package/ordinary.ts"] = "export const ordinary = true;",
            [root + "/load.ts"] = "import \"profile-package/ProfileCard.vue\";\nimport \"profile-package/ordinary\";",
            [root + "/main.ts"] = "profileTitle;",
        };
        using var session = new AutoImportTestSession(VfsTestUtil.FromMap(files, CaseSensitivity.CaseInsensitive), root, ContentMapperTestUtil.NewSpawner());
        DocumentUri main = Uri(root + "/main.ts");
        session.DidOpenFile(main, "profileTitle;");
        session.GetLanguageServiceWithAutoImports(main);
        // The two roots of the project, and the package's mapped file that one of them refers to.
        Assert.Equal(3, ProjectBucket(session).FileCount);
    }
}
