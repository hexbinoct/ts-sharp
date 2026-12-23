// Ported from TypeScript v7.1.2: tsc/internal/ls/autoimport/{index,export,util,aliasresolver_crash}_test.go
using System.Collections.Generic;
using System.Linq;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.Module;
using TsSharp.PackageJsonParsing;
using TsSharp.Parsing;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using Xunit;
using static TsSharp.Tests.LanguageServices.AutoImport.AutoImportTestSession;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.Tests.LanguageServices.AutoImport;

public sealed class AutoImportTests
{
    private sealed record TestEntry(string EntryName, string Package) : Named
    {
        public string Name() => EntryName;
    }

    private static Index<TestEntry> NewIndex(params TestEntry[] entries)
    {
        var index = new Index<TestEntry>();
        foreach (var entry in entries) index.insertAsWords(entry);
        return index;
    }

    [Fact]
    public void IndexClone_FiltersEntriesByPackage()
    {
        var index = NewIndex(new("fooBar", "pkg-a"), new("bazQux", "pkg-b"), new("fooQux", "pkg-a"));
        var cloned = index.Clone(e => e.Package != "pkg-b");
        Assert.Equal(3, index.entries.Count);
        Assert.Equal(2, cloned.entries.Count);
        Assert.Equal("fooBar", Assert.Single(cloned.Find("fooBar", true)).EntryName);
        Assert.Empty(cloned.Find("bazQux", true));
        Assert.Equal(2, cloned.SearchWordPrefix("foo").Count);
    }

    [Fact]
    public void IndexClone_FiltersAllEntries()
    {
        Assert.Empty(new Index<TestEntry>().Clone(e => true).entries);
        var cloned = NewIndex(new("fooBar", "pkg-a"), new("bazQux", "pkg-b")).Clone(e => false);
        Assert.Empty(cloned.entries);
        Assert.Empty(cloned.index);
    }

    [Fact]
    public void ModuleIDVariants()
    {
        ModuleID zero = default;
        Assert.False(zero.AsPathKey().ok);
        Assert.Equal("", zero.AsString());
        Assert.False(zero.IsAmbient());

        var path = CaseSensitivity.CaseSensitive.PathKey(File("/project/src/a.ts").AsPath());
        var file = AutoImportUtil.fileModuleID(path);
        Assert.Equal((path, true), file.AsPathKey());
        Assert.Equal(path.AsString(), file.AsString());
        Assert.False(file.IsAmbient());

        var ambient = AutoImportUtil.ambientModuleID("node:fs");
        Assert.False(ambient.AsPathKey().ok);
        Assert.Equal("node:fs", ambient.AsString());
        Assert.True(ambient.IsAmbient());
    }

    [Theory]
    [InlineData("camelCase", "camelCase", "Case")]
    [InlineData("snake_case", "snake_case", "case")]
    [InlineData("ParseURL", "ParseURL", "URL")]
    [InlineData("XMLHttpRequest", "XMLHttpRequest", "HttpRequest", "Request")]
    [InlineData("hello", "hello")]
    [InlineData("HELLO", "HELLO")]
    [InlineData("parseHTML5Parser", "parseHTML5Parser", "HTML5Parser", "Parser")]
    [InlineData("__proto__", "__proto__", "proto__")]
    [InlineData("_private_member", "_private_member", "member")]
    [InlineData("a", "a")]
    [InlineData("A", "A")]
    [InlineData("test__double__underscore", "test__double__underscore", "double__underscore", "underscore")]
    public void WordIndices(string input, params string[] expectedWords)
    {
        var indices = new ValueListBuilder<int>([]);
        AutoImportUtil.wordIndices(input, ref indices);
        var words = new List<string>();
        foreach (int index in indices.AsSpan()) words.Add(input[index..]);
        indices.Dispose();
        Assert.Equal(expectedWords, words);
    }

    private static RootedFilePath File(string path) => TsPathUtil.RootedFilePathFromNormalized(path);

    private static System.Func<string, string> ToRealpath(IFS fs, string package)
    {
        var (toRealpath, _) = AutoImportUtil.getPackageRealpathFuncs(fs, TsPathUtil.RootedDirectoryPathFromNormalized(package));
        return path => toRealpath(File(path)).AsString();
    }

    /// <summary>
    /// Files outside the package directory (entries of node_modules) must get their real path. Otherwise one file is
    /// loaded once per path that leads to it (tsc issue 2780).
    /// </summary>
    [Fact]
    public void GetPackageRealpathFuncs_FollowsNodeModulesSymlinks()
    {
        var fs = VfsTestUtil.FromMap(new Dictionary<string, object>
        {
            ["/symlink-bin/pkg"] = Symlink("/real/bin/pkg"),
            ["/real/bin/pkg/index.d.ts"] = "export declare const a: number;",
            ["/real/bin/pkg/node_modules/.package-lock.json"] = "{}",
            ["/real/bin/pkg/node_modules/dep"] = Symlink("/real/dep"),
            ["/real/bin/pkg/node_modules/@scope/dep"] = Symlink("/real/scoped-dep"),
            ["/real/dep/index.d.ts"] = "export declare const b: number;",
            ["/real/dep/src/utils/helper.d.ts"] = "export declare const c: number;",
            ["/real/scoped-dep/index.d.ts"] = "export declare const d: number;",
        }, CaseSensitivity.CaseSensitive);
        var toRealpath = ToRealpath(fs, "/symlink-bin/pkg");

        // The order matters: files directly within node_modules, and the directory of a scope, must not seed a cache
        // entry that prevents a later package directory from following its symlink.
        Assert.Equal("/real/bin/pkg/node_modules/.package-lock.json", toRealpath("/real/bin/pkg/node_modules/.package-lock.json"));
        Assert.Equal("/real/bin/pkg/index.d.ts", toRealpath("/symlink-bin/pkg/index.d.ts"));
        Assert.Equal("/symlink-bin/pkg2/index.d.ts", toRealpath("/symlink-bin/pkg2/index.d.ts"));
        Assert.Equal("/real/dep/index.d.ts", toRealpath("/real/bin/pkg/node_modules/dep/index.d.ts"));
        Assert.Equal("/real/dep", toRealpath("/real/bin/pkg/node_modules/dep"));
        Assert.Equal("/real/bin/pkg/node_modules/@scope", toRealpath("/real/bin/pkg/node_modules/@scope"));
        Assert.Equal("/real/scoped-dep", toRealpath("/real/bin/pkg/node_modules/@scope/dep"));
        Assert.Equal("/real/dep/src/utils/helper.d.ts", toRealpath("/real/bin/pkg/node_modules/dep/src/utils/helper.d.ts"));
    }

    /// <summary>Two packages with a link to the same dependency, as in pnpm: one file, one cache key.</summary>
    [Fact]
    public void GetPackageRealpathFuncs_DuplicateCacheKeys()
    {
        var fs = VfsTestUtil.FromMap(new Dictionary<string, object>
        {
            ["/workspace/packages/app-a"] = Symlink("/store/app-a"),
            ["/workspace/packages/app-b"] = Symlink("/store/app-b"),
            ["/store/app-a/index.d.ts"] = "export declare const a: number;",
            ["/store/app-b/index.d.ts"] = "export declare const b: number;",
            ["/store/app-a/node_modules/shared-lib"] = Symlink("/store/shared-lib"),
            ["/store/app-b/node_modules/shared-lib"] = Symlink("/store/shared-lib"),
            ["/store/shared-lib/index.d.ts"] = "export declare const shared: string;",
        }, CaseSensitivity.CaseSensitive);
        Assert.Equal("/store/shared-lib/index.d.ts", ToRealpath(fs, "/workspace/packages/app-a")("/store/app-a/node_modules/shared-lib/index.d.ts"));
        Assert.Equal("/store/shared-lib/index.d.ts", ToRealpath(fs, "/workspace/packages/app-b")("/store/app-b/node_modules/shared-lib/index.d.ts"));
    }

    [Fact]
    public void GetPackageRealpathFuncs_NonSymlinkedPackageWithSymlinkedDeps()
    {
        var fs = VfsTestUtil.FromMap(new Dictionary<string, object>
        {
            ["/real/my-pkg/index.d.ts"] = "export declare const a: number;",
            ["/real/my-pkg/node_modules/dep"] = Symlink("/real/dep"),
            ["/real/dep/index.d.ts"] = "export declare const b: number;",
        }, CaseSensitivity.CaseSensitive);
        var toRealpath = ToRealpath(fs, "/real/my-pkg");
        Assert.Equal("/real/my-pkg/index.d.ts", toRealpath("/real/my-pkg/index.d.ts"));
        Assert.Equal("/real/dep/index.d.ts", toRealpath("/real/my-pkg/node_modules/dep/index.d.ts"));
    }

    private sealed class FakeCloneHost(IFS fs) : RegistryCloneHost
    {
        public IFS FS() => fs;
        public (ProjectID projectID, Program program) GetDefaultProject(PathKey path) => (null!, null!);
        public Program GetProgramForProject(ProjectID projectID) => null!;
        public InfoCacheEntry GetPackageJson(RootedFilePath fileName) => null!;
        public SourceFile GetSourceFile(RootedFilePath fileName, PathKey path) => null!;
        public void Dispose() { }
    }

    /// <summary>The checker that extracts exports has an alias resolver in place of a program. An error in the file must not crash it.</summary>
    [Fact]
    public void AliasResolver_GetDiagnosticsDoesNotPanic()
    {
        const string text = "declare function f(arg: { a: string }): () => void;\nexport const x = f({ a: 1 });\n";
        var fileName = File("/pkg/index.ts");
        var host = new FakeCloneHost(VfsTestUtil.FromMap(new Dictionary<string, string> { ["/pkg/index.ts"] = text }, CaseSensitivity.CaseSensitive));
        var sourceFile = ParserUtil.ParseSourceFile(new SourceFileParseOptions { FileName = fileName, PathKey = CaseSensitivity.CaseSensitive.PathKey(fileName.AsPath()) }, text, ScriptKind.TS);
        BinderUtil.BindSourceFile(sourceFile);
        var resolver = ModuleUtil.NewResolver(new ResolverOptions
        {
            Host = new ResolutionHost(host.FS(), TsPathUtil.RootedDirectoryPathFromNormalized("/")),
            CompilerOptions = new CompilerOptions(),
        });
        var aliasResolver = new aliasResolver([sourceFile], null!, host, resolver, (_, _) => { });
        var (checker, _) = CheckerUtil.NewChecker(aliasResolver, null);
        checker.GetDiagnostics(TestContext.Current.CancellationToken, sourceFile);
    }
}
