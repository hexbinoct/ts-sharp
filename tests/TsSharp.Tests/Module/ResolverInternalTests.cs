// Ported from TypeScript v7.1.2: tsc/internal/module/resolver_internal_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Xunit;
using static TsSharp.Tests.Module.ModuleTestUtil;

namespace TsSharp.Tests.Module;

public class ResolverInternalTests
{
    public static TheoryData<string, string, string, string, string, bool> NormalizePathForCJSResolutionCases => new()
    {
        { "file", "/project", "file", "/project/file", "/project/file", false },
        { "trailing separator", "/project", "directory/", "/project/directory", "/project/directory/", true },
        { "current directory", "/project", ".", "/project", "/project/", true },
        { "current directory with backslash", "/project", ".\\", "/project", "/project/", true },
        { "nested parent directory", "/project/src", "../lib/", "/project/lib", "/project/lib/", true },
        { "nested parent directory with backslashes", "/project/src", "..\\lib\\", "/project/lib", "/project/lib/", true },
        { "posix root", "/project", "..", "/", "/", true },
        { "drive root", "c:/project", "..", "c:/", "c:/", true },
        { "drive root without separator", "/project", "c:", "c:/", "c:/", true },
        { "UNC root without separator", "/project", "//server", "//server/", "//server/", true },
        { "URL root", "file:///project", "..", "file:///", "file:///", true },
        { "URL authority root without separator", "/project", "file://server", "file://server/", "file://server/", true },
        {
            "dynamic reserved prefix",
            "^/~ts-uri~/custom/ts-nul-authority/folder",
            "./~ts-uri-escape~file",
            "^/~ts-uri~/custom/ts-nul-authority/folder/~ts-uri-escape~7e74732d7572692d6573636170657e66696c65~",
            "^/~ts-uri~/custom/ts-nul-authority/folder/~ts-uri-escape~7e74732d7572692d6573636170657e66696c65~",
            false
        },
        {
            "dynamic reserved prefix with extension",
            "^/~ts-uri~/custom/ts-nul-authority/folder",
            "./~ts-uri-escape~file.ts",
            "^/~ts-uri~/custom/ts-nul-authority/folder/~ts-uri-escape~7e74732d7572692d6573636170657e66696c65~.ts",
            "^/~ts-uri~/custom/ts-nul-authority/folder/~ts-uri-escape~7e74732d7572692d6573636170657e66696c65~.ts",
            false
        },
        {
            "dynamic reserved directory prefix",
            "^/~ts-uri~/custom/ts-nul-authority/folder",
            "./~ts-uri-escape~dir/file",
            "^/~ts-uri~/custom/ts-nul-authority/folder/~ts-uri-escape~7e74732d7572692d6573636170657e646972~/file",
            "^/~ts-uri~/custom/ts-nul-authority/folder/~ts-uri-escape~7e74732d7572692d6573636170657e646972~/file",
            false
        },
        {
            "dynamic dotted directory intent",
            "^/~ts-uri~/custom/ts-nul-authority/folder",
            "./~ts-uri-escape~dir.js/",
            "^/~ts-uri~/custom/ts-nul-authority/folder/~ts-uri-escape~7e74732d7572692d6573636170657e6469722e6a73~",
            "^/~ts-uri~/custom/ts-nul-authority/folder/~ts-uri-escape~7e74732d7572692d6573636170657e6469722e6a73~/",
            true
        },
    };

    [Theory]
    [MemberData(nameof(NormalizePathForCJSResolutionCases))]
    public void TestNormalizePathForCJSResolutionPreservesDirectoryIntent(string name, string containingDirectory, string moduleName, string path, string text, bool directoryOnly)
    {
        _ = name;
        ResolutionCandidate candidate = ModuleUtil.NormalizePathForCJSResolution(TsPathUtil.RootedDirectoryPathFromNormalized(containingDirectory), moduleName);
        Assert.Equal(File(path).AsPath(), candidate.Path);
        Assert.Equal(directoryOnly, candidate.DirectoryOnly);
        Assert.Equal(text, candidate.AsString());
        Assert.Equal(directoryOnly, candidate.HasTrailingDirectorySeparator());
    }

    [Fact]
    public void TestPackageJSONPathWithTrailingSeparatorDoesNotResolveAsFile()
    {
        IFS fs = FromMap(new() { ["/project/index.d.ts"] = "export {};" }, CaseSensitivity.CaseSensitive);
        var state = new ResolutionState(new DefaultResolver(null, fs), new CompilerOptions());

        ResolutionCandidate candidate = ResolutionCandidate.Resolve("/project", "index.d.ts/");
        Resolved? result = state.LoadFileNameFromPackageJSONField(Extensions.Declaration, candidate, "./index.d.ts/");
        Assert.True(result.ShouldContinueSearching(), $"directory-only candidate resolved as {result?.Path}");
    }

    [Theory]
    [InlineData(".js", "/project/.native.ts")]
    [InlineData("..js", "/project/..native.ts")]
    [InlineData("...js", "/project/...native.ts")]
    [InlineData(".js", "/project/.native.d.ts")]
    public void TestExtensionReplacementPreservesEmptyAndDotStems(string importName, string expected)
    {
        IFS fs = FromMap(new() { [expected] = "export {};" }, CaseSensitivity.CaseSensitive);
        var state = new ResolutionState(new DefaultResolver(new ResolutionData(), fs), new CompilerOptions { ModuleSuffixes = [".native", ""] });
        Resolved? result = state.LoadModuleFromFileNoImplicitExtensions(
            Extensions.TypeScript | Extensions.Declaration,
            ResolutionCandidate.Resolve("/project", importName));
        Assert.True(result is not null && result.Path == File(expected), $"got {result?.Path}, expected {expected}");
    }

    [Fact]
    public void TestOutputDirectoriesRemoveTrailingSeparators()
    {
        IFS fs = FromMap(new(), CaseSensitivity.CaseSensitive);
        var state = new ResolutionState(new DefaultResolver(null, fs), new CompilerOptions
        {
            DeclarationDir = TsPathUtil.RootedDirectoryPathFromAbsolute("/project/types/"),
            OutDir = TsPathUtil.RootedDirectoryPathFromAbsolute("/project/dist/"),
        });

        RootedDirectoryPath[]? directories = state.GetOutputDirectories();
        RootedDirectoryPath[] expected = [Dir("/project/types"), Dir("/project/dist")];
        Assert.NotNull(directories);
        Assert.Equal(expected.Length, directories.Length);
        for (int i = 0; i < directories.Length; i++)
        {
            Assert.Equal(expected[i], directories[i]);
        }
    }
}
