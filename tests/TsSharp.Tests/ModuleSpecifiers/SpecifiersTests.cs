// Ported from TypeScript v7.1.2: tsc/internal/modulespecifiers/specifiers_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.ModuleSpecifiers;
using TsSharp.PackageJsonParsing;
using TsSharp.Symlinks;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Xunit;
using static TsSharp.ModuleSpecifiers.ModuleSpecifiersUtil;

namespace TsSharp.Tests.ModuleSpecifiers;

public class SpecifiersTests
{
    [Theory]
    [InlineData("/workspace/node_modules/pkg/lib/index.d.ts", "/workspace", "/workspace/node_modules", "/workspace/node_modules/pkg", "pkg", "lib/index.d.ts", false, false)]
    [InlineData("/node_modules/@scope/pkg/index.d.ts", "/", "/node_modules", "/node_modules/@scope/pkg", "@scope/pkg", "index.d.ts", false, false)]
    [InlineData("c:/node_modules/pkg/index.d.ts", "c:/", "c:/node_modules", "c:/node_modules/pkg", "pkg", "index.d.ts", false, false)]
    [InlineData("/workspace/node_modules/pkg/node_modules/@scope/dep/index.d.ts", "/workspace", "/workspace/node_modules", "/workspace/node_modules/pkg/node_modules/@scope/dep", "@scope/dep", "index.d.ts", true, false)]
    public void GetNodeModulePathParts(string path, string topLevelNodeModulesSearchRoot, string topLevelNodeModulesDirectory,
        string packageRootDirectory, string packageName, string packageRelativePath, bool hasNestedNodeModules, bool isDirectNodeModulesFile)
    {
        NodeModulePathParts? parts = ModuleSpecifiersUtil.GetNodeModulePathParts((RootedFilePath)path);
        Assert.NotNull(parts);
        Assert.Equal((RootedDirectoryPath)topLevelNodeModulesSearchRoot, parts.TopLevelNodeModulesSearchRoot);
        Assert.Equal((RootedDirectoryPath)topLevelNodeModulesDirectory, parts.TopLevelNodeModulesDirectory);
        Assert.Equal((RootedDirectoryPath)packageRootDirectory, parts.PackageRootDirectory);
        Assert.Equal(packageName, parts.PackageName);
        Assert.Equal((RelativePath)packageRelativePath, parts.PackageRelativePath);
        Assert.Equal(hasNestedNodeModules, parts.HasNestedNodeModules);
        Assert.Equal(isDirectNodeModulesFile, parts.IsDirectNodeModulesFile);
    }

    [Fact]
    public void GetNodeModulePathPartsNilAndDirect()
    {
        foreach (string path in new[] { "/workspace/src/index.ts" })
        {
            Assert.Null(ModuleSpecifiersUtil.GetNodeModulePathParts((RootedFilePath)path));
        }

        NodeModulePathParts? direct = ModuleSpecifiersUtil.GetNodeModulePathParts((RootedFilePath)"/workspace/node_modules/pkg");
        Assert.True(direct is not null && direct.IsDirectNodeModulesFile && direct.PackageName == "pkg", $"GetNodeModulePathParts for direct node_modules file = {direct}");
        NodeModulePathParts? directScoped = ModuleSpecifiersUtil.GetNodeModulePathParts((RootedFilePath)"/workspace/node_modules/@scope");
        Assert.True(directScoped is not null && directScoped.IsDirectNodeModulesFile && directScoped.PackageName == "@scope", $"GetNodeModulePathParts for direct scoped node_modules file = {directScoped}");
    }

    // Mock host for testing
    private sealed class MockModuleSpecifierGenerationHost : ModuleSpecifierGenerationHost
    {
        public RootedDirectoryPath currentDir;
        public string[]? contentMapperExtensions = null; // Go: set by no test here
        public CaseSensitivity caseSensitivity;
        public KnownSymlinks? symlinkCache;
        public Dictionary<RootedFilePath, bool>? existingFiles;
        public readonly List<RootedFilePath> fileExistsCalls = new();

        public RootedDirectoryPath BaseDirectory() => currentDir;

        public CaseSensitivity CaseSensitivity() => caseSensitivity;

        public KnownSymlinks? GetSymlinkCache() => symlinkCache;

        public ResolvedModule? ResolveModuleName(string moduleName, RootedFilePath containingFile, ModuleKind resolutionMode) => null;

        public RootedDirectoryPath GetGlobalTypingsCacheLocation() => default;

        public RootedDirectoryPath CommonSourceDirectory() => currentDir;

        public string ContentMapperExtensionForFileName(RootedFilePath fileName) =>
            fileName.LongestExtension(contentMapperExtensions, CaseSensitivity());

        public ExtensionRewrite[]? ContentMapperExtensionRewrites() => null;

        public SourceOutputAndProjectReference? GetProjectReferenceFromSource(PathKey path) => null;

        public RootedFilePath[]? GetRedirectTargets(PathKey path) => null;

        public RootedFilePath GetSourceOfProjectReferenceIfOutputIncluded(HasFileName file) => file.FileName();

        public bool FileExists(RootedFilePath path)
        {
            fileExistsCalls.Add(path);
            if (existingFiles is not null)
            {
                return existingFiles.TryGetValue(path, out bool exists) && exists;
            }
            return true; // Mock implementation
        }

        public RootedDirectoryPath GetNearestAncestorDirectoryWithPackageJson(RootedDirectoryPath dirname) => default;

        public InfoCacheEntry? GetPackageJsonInfo(RootedFilePath pkgJsonPath) => null;

        public ModuleKind GetDefaultResolutionModeForFile(HasFileName file) => ResolutionMode.None;

        public ResolvedModule? GetResolvedModuleFromModuleSpecifier(HasFileName file, Node moduleSpecifier) => null;

        public ModuleKind GetModeForUsageLocation(HasFileName file, Node moduleSpecifier) => ResolutionMode.None;
    }

    [Theory]
    [InlineData("basic file path", "/project/src/main.ts", "/project/lib/utils.ts", false, 1, new[] { "/project/lib/utils.ts" })]
    [InlineData("symlink preference false", "/project/src/main.ts", "/project/lib/utils.ts", false, 1, null)]
    [InlineData("symlink preference true", "/project/src/main.ts", "/project/lib/utils.ts", true, 1, null)]
    [InlineData("ignored path with no alternatives", "/project/src/main.ts", "/project/node_modules/.pnpm/file.ts", false, 1, null)] // Should return 1 because there's no better option (all paths are ignored)
    public void GetEachFileNameOfModule(string name, string importingFile, string importedFile, bool preferSymlinks, int expectedCount, string[]? expectedPaths)
    {
        _ = name;
        var host = new MockModuleSpecifierGenerationHost
        {
            currentDir = (RootedDirectoryPath)"/project",
            caseSensitivity = TsSharp.TsPath.CaseSensitivity.CaseSensitive,
            symlinkCache = SymlinksUtil.NewKnownSymlinks(TsSharp.TsPath.CaseSensitivity.CaseSensitive),
        };

        List<ModulePath> result = ModuleSpecifiersUtil.GetEachFileNameOfModule(
            TsPathUtil.ToRootedFilePath(importingFile, host.BaseDirectory()),
            TsPathUtil.ToRootedFilePath(importedFile, host.BaseDirectory()),
            host,
            preferSymlinks);

        Assert.Equal(expectedCount, result.Count);

        if (expectedPaths is not null)
        {
            for (int i = 0; i < expectedPaths.Length; i++)
            {
                Assert.True(i < result.Count, $"Expected path {i}: {expectedPaths[i]}, but result has only {result.Count} paths");
                Assert.Equal(expectedPaths[i], result[i].FileName.AsString());
            }
        }

        for (int i = 0; i < result.Count; i++)
        {
            Assert.False(result[i].FileName.IsEmpty, $"Path {i} has empty FileName");
        }
    }

    [Fact]
    public void GetEachFileNameOfModuleWithSymlinks()
    {
        var host = new MockModuleSpecifierGenerationHost
        {
            currentDir = (RootedDirectoryPath)"/project",
            caseSensitivity = TsSharp.TsPath.CaseSensitivity.CaseSensitive,
            symlinkCache = SymlinksUtil.NewKnownSymlinks(TsSharp.TsPath.CaseSensitivity.CaseSensitive),
        };

        PathKey symlinkPath = TsSharp.TsPath.CaseSensitivity.CaseSensitive.PathKey((RootedPath)"/project/symlink");
        var realDirectory = new KnownDirectoryLink
        {
            Real = (RootedDirectoryPath)"/real/path",
            RealPath = TsSharp.TsPath.CaseSensitivity.CaseSensitive.PathKey((RootedPath)"/real/path"),
        };
        host.symlinkCache.SetDirectory((RootedDirectoryPath)"/project/symlink", symlinkPath, realDirectory);

        List<ModulePath> result = ModuleSpecifiersUtil.GetEachFileNameOfModule((RootedFilePath)"/project/src/main.ts", (RootedFilePath)"/real/path/file.ts", host, true);

        // Should find the symlink path
        bool found = false;
        foreach (ModulePath path in result)
        {
            if (path.FileName == (RootedFilePath)"/project/symlink/file.ts")
            {
                found = true;
                break;
            }
        }

        Assert.True(found, "Expected to find symlink path /project/symlink/file.ts");
    }

    [Theory]
    [InlineData("contains node_modules", "/project/node_modules/lodash/index.js", true)]
    [InlineData("does not contain node_modules", "/project/src/utils.ts", false)]
    [InlineData("node_modules in middle", "/project/packages/node_modules/pkg/file.js", true)]
    [InlineData("empty path", "", false)]
    public void ModuleSpecifierContainsNodeModules(string name, string path, bool expected)
    {
        _ = name;
        Assert.Equal(expected, ModuleSpecifiersUtil.ModuleSpecifierContainsNodeModules(TsPathUtil.ToModuleSpecifier(path)));
    }

    [Fact]
    public void IsPackageMainFilePreservesDirectoryIntent()
    {
        var packageRoot = (RootedDirectoryPath)"/project/node_modules/pkg";

        Assert.False(IsPackageMainFile((RootedFilePath)"/project/node_modules/pkg/types.d.ts", packageRoot, "./types/", "", TsSharp.TsPath.CaseSensitivity.CaseSensitive),
            "slash-terminated package entrypoint must not match the sibling declaration file");
        Assert.True(IsPackageMainFile((RootedFilePath)"/project/node_modules/pkg/types/index.d.ts", packageRoot, "./types/", "", TsSharp.TsPath.CaseSensitivity.CaseSensitive),
            "slash-terminated package entrypoint should match its index declaration");
        Assert.True(IsPackageMainFile((RootedFilePath)"/project/node_modules/pkg/types.d.ts", packageRoot, "./types", "", TsSharp.TsPath.CaseSensitivity.CaseSensitive),
            "extensionless package entrypoint should match the declaration file");
    }

    [Theory]
    [InlineData("ignored path", "/project/node_modules/.pnpm/file.ts", true)]
    [InlineData("not ignored path", "/project/src/file.ts", false)]
    public void ContainsIgnoredPath(string name, string path, bool expected)
    {
        _ = name;
        Assert.Equal(expected, ModuleSpecifiersUtil.ContainsIgnoredPath(TsPathUtil.RootedFilePathFromNormalized(path)));
    }

    [Theory]
    [InlineData("json declaration file", "/project/foo.d.json.ts", "/project/foo.json")]
    [InlineData("multi-dot source extension declaration file", "/project/foo.module.d.css.ts", "/project/foo.module.css")]
    [InlineData("plain dts file ignored", "/project/foo.d.ts", "")]
    public void TryGetRealFileNameForNonJSDeclarationFileName(string name, string fileName, string expected)
    {
        _ = name;
        Assert.Equal(expected, ModuleSpecifiersUtil.TryGetRealFileNameForNonJSDeclarationFileName(fileName));
    }

    [Fact]
    public void ProcessEndingChecksRootedFilePath()
    {
        var host = new MockModuleSpecifierGenerationHost
        {
            currentDir = (RootedDirectoryPath)"/wrong",
            caseSensitivity = TsSharp.TsPath.CaseSensitivity.CaseSensitive,
            existingFiles = new Dictionary<RootedFilePath, bool>
            {
                [(RootedFilePath)"/project/src/lib.ts"] = true,
            },
        };

        ModuleSpecifier result = ProcessEnding(
            TsPathUtil.ToModuleSpecifier("./lib/index.ts"),
            (RootedFilePath)"/project/src/lib/index.ts",
            [ModuleSpecifierEnding.Minimal],
            new CompilerOptions(),
            host);
        Assert.Equal((ModuleSpecifier)"./lib/index", result);
        Assert.Contains((RootedFilePath)"/project/src/lib.ts", host.fileExistsCalls);
    }

    [Theory]
    [InlineData("..", true)]
    [InlineData("../sibling.ts", true)]
    [InlineData("..foo.ts", false)]
    [InlineData("child/..foo.ts", false)]
    public void IsPathRelativeToParent(string path, bool expected)
    {
        Assert.Equal(expected, ModuleSpecifiersUtil.IsPathRelativeToParent((RelativePath)path));
    }

    [Fact]
    public void TryGetModuleNameFromExportsOrImportsTrailingSeparatorTarget()
    {
        var exports = new ExportsOrImports
        {
            Type = JSONValueType.String,
            Value = "./dist/internal/",
        };
        var host = new MockModuleSpecifierGenerationHost { caseSensitivity = TsSharp.TsPath.CaseSensitivity.CaseSensitive };
        Assert.True(TryGetModuleNameFromExportsOrImports(
            new CompilerOptions(),
            host,
            (RootedFilePath)"/pkg/dist/internal/file.ts",
            (RootedDirectoryPath)"/pkg",
            "#internal/",
            exports,
            null,
            MatchingMode.Directory,
            true,
            false) != "", "directory target with a trailing separator should match");
        string result = TryGetModuleNameFromExportsOrImports(
            new CompilerOptions(),
            host,
            (RootedFilePath)"/pkg/dist/internal/file.ts",
            (RootedDirectoryPath)"/pkg",
            "#internal",
            exports,
            null,
            MatchingMode.Exact,
            true,
            false);
        Assert.True(result == "", $"exact target with a trailing separator matched as \"{result}\"");
    }

    [Theory]
    [InlineData("match", "/pkg/src/things/thing1/index.ts", "./src/things/thing1")]
    [InlineData("mismatch with matching leading and trailing strings", "/pkg/src/things/index.ts", "")]
    public void TryGetModuleNameFromExportsOrImportsWithExportsPattern(string name, string targetFilePath, string expected)
    {
        _ = name;
        string result = TryGetModuleNameFromExportsOrImports(
            new CompilerOptions(),
            new MockModuleSpecifierGenerationHost(),
            TsPathUtil.RootedFilePathFromNormalized(targetFilePath),
            (RootedDirectoryPath)"/pkg",
            "./src/things/*",
            new ExportsOrImports
            {
                Type = JSONValueType.String,
                Value = "./src/things/*/index.js",
            },
            [],
            MatchingMode.Pattern,
            false,
            false);
        Assert.Equal(expected, result);
    }
}
