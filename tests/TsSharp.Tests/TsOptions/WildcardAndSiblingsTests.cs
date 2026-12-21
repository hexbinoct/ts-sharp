// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/wildcarddirectories_test.go and
// tsc/internal/tsoptions/extensionsiblings_test.go (TestExtensionSiblingKey). TestGetFileNamesExtensionPriority needs
// vfsmatch.ReadDirectory (vfs lane) and is not ported yet. getWildcardDirectories builds vfsmatch spec matchers, so
// those tests are skipped at run time while vfsmatch is a shim.
using System;
using System.Collections.Generic;
using TsSharp.Core;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.TsOptions;

public class WildcardDirectoriesTests
{
    private static Dictionary<RootedDirectoryPath, bool>? GetWildcardDirectories(string[]? include, string[]? exclude, string currentDirectory, CaseSensitivity caseSensitivity)
    {
        try
        {
            return TsOptionsUtil.GetWildcardDirectories(include, exclude, (RootedDirectoryPath)currentDirectory, caseSensitivity);
        }
        catch (NotImplementedException e) when (e.Message.StartsWith("port:", StringComparison.Ordinal))
        {
            Assert.Skip("needs a cross-lane API that is not on main yet: " + e.Message);
            throw;
        }
    }

    [Fact]
    public void TestGetWildcardDirectories_DotPrefixedIncludeWithDotDirExclude()
    {
        // https://github.com/microsoft/TypeScript/tsc/issues/3733
        // "./"-prefixed include specs must be fully normalized before being tested
        // against exclude patterns; otherwise the leftover literal "." path segment
        // matches dot-directory excludes like "**/.*/", silently dropping every
        // wildcard directory (and with them, root file watching for the config).
        Dictionary<RootedDirectoryPath, bool>? result = GetWildcardDirectories(
            ["./app/**/*.ts", "./app/**/*.tsx"],
            ["**/node_modules", "**/.*/", "./build"],
            "/home/projects/monorepo/apps/web",
            CaseSensitivity.CaseSensitive);
        Assert.Equal(new Dictionary<RootedDirectoryPath, bool> { [(RootedDirectoryPath)"/home/projects/monorepo/apps/web/app"] = true }, result);
    }

    [Fact]
    public void TestGetWildcardDirectories_DriveRoot()
    {
        Dictionary<RootedDirectoryPath, bool>? result = GetWildcardDirectories(
            ["*.ts"],
            null,
            "c:/",
            CaseSensitivity.CaseInsensitive);
        Assert.Equal(new Dictionary<RootedDirectoryPath, bool> { [(RootedDirectoryPath)"c:/"] = false }, result);
    }

    public static TheoryData<string, string[], string[], string, CaseSensitivity> NonASCIICases() => new()
    {
        { "Norwegian character æ in path", ["src/**/*.test.ts", "src/**/*.stories.ts", "src/**/*.mdx"], ["node_modules"], "C:/Users/TobiasLægreid/dev/app/frontend/packages/react", CaseSensitivity.CaseInsensitive },
        { "Japanese characters in path", ["src/**/*.ts"], ["テスト"], "/Users/ユーザー/プロジェクト", CaseSensitivity.CaseSensitive },
        { "Chinese characters in path", ["源代码/**/*.js"], ["节点模块"], "/home/用户/项目", CaseSensitivity.CaseSensitive },
        { "Various Unicode characters", ["src/**/*.ts"], ["node_modules"], "/Users/Müller/café/naïve/résumé", CaseSensitivity.CaseInsensitive },
    };

    [Theory]
    [MemberData(nameof(NonASCIICases))]
    public void TestGetWildcardDirectories_NonASCIICharacters(string name, string[] include, string[] exclude, string currentDirectory, CaseSensitivity caseSensitivity)
    {
        _ = name;
        Dictionary<RootedDirectoryPath, bool>? result = GetWildcardDirectories(include, exclude, currentDirectory, caseSensitivity);
        Assert.NotNull(result); // expected non-nil result
    }
}

public class ExtensionSiblingsTests
{
    [Fact]
    public void TestExtensionSiblingKey()
    {
        string[] files =
        [
            "/p/a.ts", "/p/A.TS", "/p/Foo.d.ts", "/p/Foo.D.TS", "/p/x.d.mts", "/p/x.d.cts",
            "/p/x.d.json.ts", "/p/Comp.vue", "/p/Comp.d.vue.ts", "/p/noext", "/p/dir.v1/a.js",
            "/p/İstanbul.tsx", "c:/P/a.mjs", "//server/share/A.cjs", "file:///c:/P/a.ts",
            "^/untitled/ts-nul-authority/Untitled-1.ts", "^/~ts-uri~/custom/authority/A.ts",
        ];
        string[] exts = [.. CoreUtil.Flatten<string>(TsPathUtil.AllSupportedExtensionsWithJson)!, ".vue", ".d.vue.ts"];
        foreach (CaseSensitivity caseSensitivity in new[] { CaseSensitivity.CaseSensitive, CaseSensitivity.CaseInsensitive })
        {
            PathKey KeyMapper(RootedFilePath f) => caseSensitivity.PathKey(f.AsPath());
            foreach (string name in files)
            {
                RootedFilePath file = TsPathUtil.RootedFilePathFromNormalized(name);
                ExtensionSiblings siblings = TsOptionsUtil.NewExtensionSiblings(file, KeyMapper(file), KeyMapper);
                foreach (string ext in exts)
                {
                    Assert.True(KeyMapper(file.ChangeExtension(ext)) == siblings.SiblingKey(ext), $"{caseSensitivity} {name} -> {ext}");
                }
            }
        }

        static PathKey Insensitive(RootedFilePath f) => CaseSensitivity.CaseInsensitive.PathKey(f.AsPath());
        foreach ((string name, bool derived) in new[]
        {
            ("/p/A.ts", true),
            ("/p/A.TS", false), // canonical key's extension differs from the file's
            ("/p/noext", false),
            ("^/~ts-uri~/custom/authority/a.ts", false),
        })
        {
            RootedFilePath file = TsPathUtil.RootedFilePathFromNormalized(name);
            ExtensionSiblings siblings = TsOptionsUtil.NewExtensionSiblings(file, Insensitive(file), Insensitive);
            Assert.True((siblings.KeyMapper is null) == derived, name);
        }
    }
}
