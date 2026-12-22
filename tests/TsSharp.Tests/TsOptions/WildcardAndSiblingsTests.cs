// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/wildcarddirectories_test.go and
// tsc/internal/tsoptions/extensionsiblings_test.go. The differential part of TestGetFileNamesExtensionPriority draws its
// file sets from Go's math/rand/v2 PCG (GoRand), so it checks the same 3000 cases as Go.
using System;
using System.Collections.Generic;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Tests.TestUtil;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsMatch;
using TsSharp.Vfs.VfsTest;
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

public class GetFileNamesExtensionPriorityTests
{
    private static readonly RootedDirectoryPath s_basePath = (RootedDirectoryPath)"/p";

    private static PathPattern Pattern(string s) => TsPathUtil.ToPathPattern("/p/" + s);

    public static TheoryData<string[], string[], string[]?, bool, bool, string[]> Examples() => new()
    {
        { ["a.ts", "a.d.ts"], ["**/*"], null, false, false, ["/p/a.ts"] },
        { ["a.ts", "a.tsx"], ["**/*"], null, false, false, ["/p/a.ts"] },
        { ["a.ts", "a.js"], ["**/*"], null, true, false, ["/p/a.ts"] },
        { ["a.js", "a.ts"], ["**/*.js", "**/*.ts"], null, true, false, ["/p/a.ts"] },
        { ["a.d.ts", "a.js"], ["**/*"], null, true, false, ["/p/a.d.ts", "/p/a.js"] },
        { ["a.mts", "a.d.mts", "a.cts", "a.d.cts"], ["**/*"], null, false, false, ["/p/a.cts", "/p/a.d.cts", "/p/a.mts"] },
        { ["A.ts", "a.d.ts"], ["**/*"], null, false, true, ["/p/A.ts"] },
        { ["A.ts", "a.d.ts"], ["**/*"], null, false, false, ["/p/A.ts", "/p/a.d.ts"] },
        { ["a.d.ts", "a.ts"], ["**/*"], ["a.d.ts"], false, false, ["/p/a.d.ts", "/p/a.ts"] },
        { ["a.ts", "a.d.ts"], ["**/*"], ["a.ts"], false, false, ["/p/a.ts"] },
    };

    [Theory]
    [MemberData(nameof(Examples))]
    public void TestGetFileNamesExtensionPriorityExamples(string[] files, string[] include, string[]? literals, bool allowJs, bool insens, string[] expected)
    {
        (List<string>? got, List<string>? want) = RunGetFileNames(files, include, literals, allowJs, insens, null);
        got?.Sort(StringUtil.CompareCodePoints);
        want?.Sort(StringUtil.CompareCodePoints);
        Assert.Equal(expected, got);
        Assert.Equal(expected, want);
    }

    [Fact]
    public void TestGetFileNamesExtensionPriorityDifferential()
    {
        string[] stems = ["a", "A", "sub/a", "b.d", "\u0130"];
        string[] exts = [".ts", ".tsx", ".d.ts", ".js", ".jsx", ".mts", ".d.mts", ".cts", ".d.cts", ".mjs", ".cjs", ".vue", ".d.vue.ts", ".TS", ".D.TS"];
        string[][] includes = [["**/*"], ["**/*.js", "**/*.ts"], ["**/*.d.ts", "**/*.ts", "**/*.tsx"], ["**/*.vue", "**/*"], ["**/*.mjs", "**/*.mts", "**/*.d.mts"]];
        var rng = new GoRand(1, 2);
        for (int i = 0; i < 3000; i++)
        {
            var files = new List<string>();
            foreach (string stem in stems)
            {
                foreach (string ext in exts)
                {
                    if (rng.IntN(4) == 0)
                    {
                        files.Add(stem + ext);
                    }
                }
            }
            string[]? literals = null;
            if (files.Count > 0 && rng.IntN(3) == 0)
            {
                literals = [files[rng.IntN(files.Count)]];
            }
            string[]? extra = null;
            if (i % 2 == 0)
            {
                extra = [".vue"];
            }
            (List<string>? got, List<string>? want) = RunGetFileNames(files.ToArray(), includes[i % includes.Length], literals, i % 3 != 0, i % 4 < 2, extra);
            Assert.True(GoReflect.DeepEqual(got?.ToArray(), want?.ToArray()), $"case {i}: got [{string.Join(", ", got ?? [])}], want [{string.Join(", ", want ?? [])}]");
        }
    }

    private static (List<string>? got, List<string>? want) RunGetFileNames(string[] files, string[] include, string[]? literals, bool allowJs, bool insensitive, string[]? extra)
    {
        CaseSensitivity caseSensitivity = insensitive ? CaseSensitivity.CaseInsensitive : CaseSensitivity.CaseSensitive;
        var contents = new Dictionary<string, string>();
        var seen = new HashSet<PathKey>();
        foreach (string f in files)
        {
            PathKey key = caseSensitivity.PathKey(TsPathUtil.RootedPathFromNormalized("/p/" + f));
            if (seen.Add(key))
            {
                contents["/p/" + f] = "";
            }
        }
        IFS host = VfsTestUtil.FromMap(contents, caseSensitivity);
        var specs = new ConfigFileSpecs();
        var filesSpec = new List<FileSpec>();
        var fileNames = new List<RootedFilePath>();
        foreach (string l in literals ?? [])
        {
            filesSpec.Add(TsPathUtil.ToFileSpec(l));
            fileNames.Add(s_basePath.ResolveFile(l));
        }
        if (filesSpec.Count > 0)
        {
            specs.ValidatedFilesSpec = filesSpec.ToArray();
            specs.ValidatedFileNames = fileNames.ToArray();
        }
        var includeSpecs = new List<PathPattern>();
        foreach (string i in include)
        {
            includeSpecs.Add(Pattern(i));
        }
        if (includeSpecs.Count > 0)
        {
            specs.ValidatedIncludeSpecs = includeSpecs.ToArray();
        }
        var options = new CompilerOptions { AllowJs = CoreUtil.BoolToTristate(allowJs) };
        (RootedFilePath[] result, _) = TsOptionsUtil.GetFileNamesFromConfigSpecs(specs, s_basePath, options, host, extra, null);
        List<string>? got = null;
        foreach (RootedFilePath f in result)
        {
            (got ??= []).Add(f.AsString());
        }
        List<string>? want = null;
        foreach (RootedFilePath f in ReferenceGetFileNames(specs, s_basePath, options, host, extra))
        {
            (want ??= []).Add(f.AsString());
        }
        return (got, want);
    }

    /// <summary>
    /// referenceGetFileNames is getFileNamesFromConfigSpecs without JSON handling, computing sibling keys by changing
    /// the extension and remapping.
    /// </summary>
    private static List<RootedFilePath> ReferenceGetFileNames(ConfigFileSpecs specs, RootedDirectoryPath basePath, CompilerOptions options, IFS host, string[]? extra)
    {
        PathKey KeyMapper(RootedFilePath f) => host.CaseSensitivity().PathKey(f.AsPath());
        var literalFileMap = new OrderedMap<PathKey, RootedFilePath>();
        var wildcardFileMap = new OrderedMap<PathKey, RootedFilePath>();
        string[][] supported = TsOptionsUtil.GetSupportedExtensions(options, extra);
        foreach (RootedFilePath f in specs.ValidatedFileNames ?? [])
        {
            literalFileMap.Set(KeyMapper(f), f);
        }
        bool HasFile(RootedFilePath f)
        {
            PathKey k = KeyMapper(f);
            return literalFileMap.Has(k) || wildcardFileMap.Has(k);
        }
        List<string> MatchingGroups(RootedFilePath file)
        {
            var group = new List<string>();
            foreach (string[] g in supported)
            {
                if (file.ExtensionIsOneOf(g))
                {
                    group.AddRange(g);
                }
            }
            return group;
        }
        string[] flattened = CoreUtil.Flatten<string>(supported)?.ToArray() ?? [];
        foreach (RootedFilePath file in VfsMatchUtil.ReadDirectory<PathPattern>(host, basePath, flattened, specs.ValidatedExcludeSpecs, specs.ValidatedIncludeSpecs, VfsMatchUtil.UnlimitedDepth))
        {
            List<string> group = MatchingGroups(file);
            bool higher = false;
            foreach (string ext in group)
            {
                if (file.ExtensionIs(ext) && (ext != TsPathUtil.ExtensionTs || !file.ExtensionIs(TsPathUtil.ExtensionDts)))
                {
                    break;
                }
                if (HasFile(file.ChangeExtension(ext)))
                {
                    if (ext == TsPathUtil.ExtensionDts && (file.ExtensionIs(TsPathUtil.ExtensionJs) || file.ExtensionIs(TsPathUtil.ExtensionJsx)))
                    {
                        continue;
                    }
                    higher = true;
                    break;
                }
            }
            if (higher)
            {
                continue;
            }
            for (int j = group.Count - 1; j >= 0; j--)
            {
                string ext = group[j];
                if (file.ExtensionIs(ext))
                {
                    break;
                }
                wildcardFileMap.Delete(KeyMapper(file.ChangeExtension(ext)));
            }
            PathKey key = KeyMapper(file);
            if (!literalFileMap.Has(key) && !wildcardFileMap.Has(key))
            {
                wildcardFileMap.Set(key, file);
            }
        }
        var result = new List<RootedFilePath>();
        foreach (RootedFilePath f in literalFileMap.Values())
        {
            result.Add(f);
        }
        foreach (RootedFilePath f in wildcardFileMap.Values())
        {
            result.Add(f);
        }
        return result;
    }
}
