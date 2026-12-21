// Ported from TypeScript v7.1.2: tsc/internal/module/resolver_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.Collections;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.PackageJsonParsing;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Xunit;
using static TsSharp.Tests.Module.ModuleTestUtil;

namespace TsSharp.Tests.Module;

public class ResolverTests
{
    private static readonly TimeSpan SignalTimeout = TimeSpan.FromSeconds(30);

    private static DefaultResolver[] WithRebound(DefaultResolver resolver, IResolutionHost host) =>
        [resolver, resolver.GetResolutionData().Clone().NewResolver(host)];

    private static ResolvedModule Resolve(IResolver resolver, string moduleName, string containingFile, ModuleKind mode)
    {
        (ResolvedModule? module, _, Exception? err) = resolver.ResolveModuleName(moduleName, File(containingFile), mode, null);
        Assert.Null(err);
        return module!;
    }

    private static CompilerOptions BundlerESNext() => new()
    {
        ModuleResolution = ModuleResolutionKind.Bundler,
        Module = ModuleKind.ESNext,
        Target = ScriptTarget.ESNext,
    };

    private static InfoCacheEntry? FirstExistingPackageJson(DefaultResolver resolver)
    {
        InfoCacheEntry? packageJson = null;
        resolver.PackageJsonCacheEntries((_, entry) =>
        {
            if (entry.Exists())
            {
                packageJson = entry;
                return false;
            }
            return true;
        });
        return packageJson;
    }

    [Theory]
    [InlineData(CaseSensitivity.CaseSensitive)]
    [InlineData(CaseSensitivity.CaseInsensitive)]
    public void TestExtraExtensionResolution(CaseSensitivity sensitivity)
    {
        IFS fs = FromMap(new()
        {
            ["/project/blob.toml"] = "",
            ["/project/other.toml"] = "",
            ["/project/other.d.toml.ts"] = "",
            ["/project/not-mapped.toml"] = "",
            ["/project/other.part.d.toml.ts"] = "",
            ["/project/other.d.part.toml.ts"] = "",
        }, sensitivity);
        var host = new ResolutionTestInputs(fs, Dir("/project"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions
        {
            Host = host,
            CompilerOptions = new CompilerOptions { ModuleResolution = ModuleResolutionKind.Bundler },
            ContentMappers = new ContentMapperResolution { Extensions = [".toml", ".part.toml"] },
        });
        foreach (DefaultResolver rebound in WithRebound(resolver, host))
        {
            ResolvedModule mapped = Resolve(rebound, "./blob.toml", "/project/main.ts", ModuleKind.ESNext);
            Assert.Equal(File("/project/blob.toml"), mapped.ResolvedFileName);
            Assert.True(mapped.ResolvedUsingExtraExtensions);
            ResolvedModule other = Resolve(rebound, "./other.toml", "/project/main.ts", ModuleKind.ESNext);
            Assert.Equal(File("/project/other.toml"), other.ResolvedFileName);
            Assert.True(other.ResolvedUsingExtraExtensions);
            ResolvedModule composite = Resolve(rebound, "./other.part.toml", "/project/main.ts", ModuleKind.ESNext);
            Assert.Equal(File("/project/other.d.part.toml.ts"), composite.ResolvedFileName);
            Assert.False(composite.ResolvedUsingExtraExtensions);
            ResolvedModule unfiltered = Resolve(rebound, "./not-mapped.toml", "/project/main.ts", ModuleKind.ESNext);
            Assert.Equal(File("/project/not-mapped.toml"), unfiltered.ResolvedFileName);
            Assert.True(unfiltered.ResolvedUsingExtraExtensions);
        }
    }

    [Fact]
    public void TestExtraExtensionTypeReferenceDirectives()
    {
        IFS fs = FromMap(new()
        {
            ["/project/file.box"] = "",
            ["/project/shimmed.box"] = "",
            ["/project/shimmed.d.box.ts"] = "",
            ["/project/types/pkg/package.json"] = """{"types":"./index.box"}""",
            ["/project/types/pkg/index.box"] = "",
            ["/project/types/shimmed-pkg/package.json"] = """{"types":"./index.box"}""",
            ["/project/types/shimmed-pkg/index.box"] = "",
            ["/project/types/shimmed-pkg/index.d.box.ts"] = "",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("/project"));
        (RootedDirectoryPath[] typeRoots, string name, string expected)[] tests =
        [
            ([], "./file.box", ""),
            ([], "./shimmed.box", "/project/shimmed.d.box.ts"),
            ([Dir("/project/types")], "pkg", ""),
            ([Dir("/project/types")], "shimmed-pkg", "/project/types/shimmed-pkg/index.d.box.ts"),
        ];
        foreach ((RootedDirectoryPath[] typeRoots, string name, string expected) in tests)
        {
            DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions
            {
                Host = host,
                CompilerOptions = new CompilerOptions { TypeRoots = typeRoots },
                ContentMappers = new ContentMapperResolution { Extensions = [".box"] },
            });
            (ResolvedTypeReferenceDirective result, _) = resolver.ResolveTypeReferenceDirective(name, File("/project/main.ts"), ModuleKind.None, null);
            Assert.True(File(expected) == result.ResolvedFileName, name);
        }
    }

    public static TheoryData<string, string[]?, string, bool> ExtraExtensionIncludeModuleSuffixesCases => new()
    {
        { "unfiltered", null, "/project/blob.native.toml", true },
        { "excluded native suffix", ["blob.toml"], "/project/blob.toml", true },
        { "excluded all sources", [], "/project/blob.d.toml.native.ts", false },
    };

    [Theory]
    [MemberData(nameof(ExtraExtensionIncludeModuleSuffixesCases))]
    public void TestExtraExtensionIncludeModuleSuffixes(string name, string[]? include, string expected, bool mapped)
    {
        _ = name;
        IFS fs = FromMap(new()
        {
            ["/project/blob.native.toml"] = "",
            ["/project/blob.toml"] = "",
            ["/project/blob.d.toml.native.ts"] = "",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("/project"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions
        {
            Host = host,
            CompilerOptions = new CompilerOptions
            {
                ModuleResolution = ModuleResolutionKind.Bundler,
                ModuleSuffixes = [".native", ""],
            },
            ContentMappers = new ContentMapperResolution
            {
                Extensions = [".toml"],
                FileMatcher = ContentMapperUtil.NewFileMatcher([new Mapper { Extensions = [".toml"], Include = include }], Dir("/project"), fs.CaseSensitivity()),
            },
        });
        foreach (DefaultResolver rebound in WithRebound(resolver, host))
        {
            ResolvedModule result = Resolve(rebound, "./blob.toml", "/project/main.ts", ModuleKind.ESNext);
            Assert.Equal(File(expected), result.ResolvedFileName);
            Assert.Equal(mapped, result.ResolvedUsingExtraExtensions);
        }
    }

    [Fact]
    public void TestExtraExtensionModuleFromTypeRoots()
    {
        IFS fs = FromMap(new() { ["/project/types/data.box"] = "" }, CaseSensitivity.CaseSensitive);
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions
        {
            Host = new ResolutionTestInputs(fs, Dir("/project")),
            CompilerOptions = new CompilerOptions
            {
                ModuleResolution = ModuleResolutionKind.Bundler,
                TypeRoots = [Dir("/project/types")],
            },
            ContentMappers = new ContentMapperResolution { Extensions = [".box"] },
        });
        ResolvedModule result = Resolve(resolver, "data.box", "/project/main.ts", ModuleKind.ESNext);
        Assert.Equal(File("/project/types/data.box"), result.ResolvedFileName);
        Assert.True(result.ResolvedUsingExtraExtensions);
    }

    [Theory]
    [InlineData("suffixed source", "/project/blob.native.toml", true)]
    [InlineData("declaration fallback", "/project/blob.d.toml.native.ts", false)]
    public void TestExtraExtensionModuleSuffixes(string name, string target, bool hasSource)
    {
        _ = name;
        var files = new Dictionary<string, string> { ["/project/blob.d.toml.native.ts"] = "" };
        if (hasSource)
        {
            files["/project/blob.native.toml"] = "";
            files["/project/blob.toml"] = "";
        }
        IFS fs = FromMap(files, CaseSensitivity.CaseSensitive);
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions
        {
            Host = new ResolutionTestInputs(fs, Dir("/project")),
            CompilerOptions = new CompilerOptions
            {
                ModuleResolution = ModuleResolutionKind.Bundler,
                ModuleSuffixes = [".native", ""],
            },
            ContentMappers = new ContentMapperResolution { Extensions = [".toml"] },
        });
        ResolvedModule result = Resolve(resolver, "./blob.toml", "/project/main.ts", ModuleKind.ESNext);
        Assert.Equal(TsPathUtil.RootedFilePathFromAbsolute(target), result.ResolvedFileName);
        Assert.Equal(hasSource, result.ResolvedUsingExtraExtensions);
    }

    public static TheoryData<string, string, string[]?, bool, bool> CompoundExtraExtensionModuleSuffixesCases => new()
    {
        { "no suffix fallback", "/project/blob.d.part.toml.ts", null, false, false },
        { "empty suffix fallback", "/project/blob.d.part.toml.ts", [""], false, false },
        { "native suffix fallback", "/project/blob.d.part.toml.native.ts", [".native", ""], false, false },
        { "native-only suffix fallback", "/project/blob.d.part.toml.native.ts", [".native"], false, false },
        { "suffixed source", "/project/blob.native.part.toml", [".native", ""], true, false },
        { "shorter extension fallback", "/project/blob.part.d.toml.ts", null, false, true },
        { "shorter empty suffix fallback", "/project/blob.part.d.toml.ts", [""], false, true },
        { "shorter native suffix fallback", "/project/blob.part.d.toml.native.ts", [".native", ""], false, true },
        { "shorter native-only suffix fallback", "/project/blob.part.d.toml.native.ts", [".native"], false, true },
    };

    [Theory]
    [MemberData(nameof(CompoundExtraExtensionModuleSuffixesCases))]
    public void TestCompoundExtraExtensionModuleSuffixes(string name, string target, string[]? suffixes, bool hasSource, bool onlyShorter)
    {
        _ = name;
        var files = new Dictionary<string, string>
        {
            ["/project/blob.part.d.toml.ts"] = "",
            ["/project/blob.d.part.toml.ts"] = "",
            ["/project/blob.part.d.toml.native.ts"] = "",
            ["/project/blob.d.part.toml.native.ts"] = "",
        };
        if (onlyShorter)
        {
            files.Remove("/project/blob.d.part.toml.ts");
            files.Remove("/project/blob.d.part.toml.native.ts");
        }
        if (hasSource)
        {
            files["/project/blob.native.part.toml"] = "";
            files["/project/blob.part.toml"] = "";
        }
        IFS fs = FromMap(files, CaseSensitivity.CaseSensitive);
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions
        {
            Host = new ResolutionTestInputs(fs, Dir("/project")),
            CompilerOptions = new CompilerOptions
            {
                ModuleResolution = ModuleResolutionKind.Bundler,
                ModuleSuffixes = suffixes,
            },
            ContentMappers = new ContentMapperResolution { Extensions = [".toml", ".part.toml"] },
        });
        ResolvedModule result = Resolve(resolver, "./blob.part.toml", "/project/main.ts", ModuleKind.ESNext);
        Assert.Equal(TsPathUtil.RootedFilePathFromAbsolute(target), result.ResolvedFileName);
        Assert.Equal(hasSource, result.ResolvedUsingExtraExtensions);
    }

    /// <summary>
    /// Go: <c>testutil.CheckDataOnly(reflect.TypeFor[ResolutionData](), leaves)</c> — the resolution data shared
    /// between programs must not retain hosts or opaque payloads (functions, interfaces, channels). The C# walk visits
    /// instance fields of TsSharp types and the element/generic argument types of arrays and collections.
    /// </summary>
    [Fact]
    public void TestResolverSharedData()
    {
        string? error = CheckDataOnly(typeof(ResolutionData), [typeof(global::TsSharp.Ast.Diagnostic), typeof(global::TsSharp.PackageJsonParsing.PackageJson)]);
        Assert.Null(error);
    }

    private static string? CheckDataOnly(Type root, Type[] leaves)
    {
        var seen = new HashSet<Type>(leaves) { typeof(Lock), typeof(object) };

        string? Visit(Type type, string path)
        {
            if (!seen.Add(type))
            {
                return null;
            }
            if (typeof(Delegate).IsAssignableFrom(type) || type.IsInterface || type.IsPointer)
            {
                return $"{path} contains {type}; shared data must not retain hosts or opaque payloads";
            }
            if (type.IsArray)
            {
                return Visit(type.GetElementType()!, path + "[]");
            }
            if (Nullable.GetUnderlyingType(type) is Type underlying)
            {
                return Visit(underlying, path);
            }
            if (type.IsPrimitive || type.IsEnum || type == typeof(string))
            {
                return null;
            }
            if (type.IsGenericType && type.Namespace is not null && type.Namespace.StartsWith("System", StringComparison.Ordinal))
            {
                // A BCL collection: inspect what it holds (Go: map key/value, slice element).
                foreach (Type argument in type.GetGenericArguments())
                {
                    string? error = Visit(argument, path + "[" + argument.Name + "]");
                    if (error is not null)
                    {
                        return error;
                    }
                }
                return null;
            }
            if (type.Namespace is null || !type.Namespace.StartsWith("TsSharp", StringComparison.Ordinal))
            {
                return null;
            }
            if (type.IsGenericType && type.Namespace == "TsSharp.Collections")
            {
                foreach (Type argument in type.GetGenericArguments())
                {
                    string? error = Visit(argument, path + "[" + argument.Name + "]");
                    if (error is not null)
                    {
                        return error;
                    }
                }
                return null;
            }
            for (Type? t = type; t is not null && t != typeof(object) && t != typeof(ValueType); t = t.BaseType)
            {
                foreach (FieldInfo field in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    string? error = Visit(field.FieldType, path + "." + field.Name);
                    if (error is not null)
                    {
                        return error;
                    }
                }
            }
            return null;
        }

        return Visit(root, root.Name);
    }

    /// <summary>
    /// Regression test for https://github.com/microsoft/TypeScript/tsc/issues/3526.
    /// Resolving a node_modules import with a trailing slash (e.g. `pkg/`) must produce the same result as without one.
    /// </summary>
    [Fact]
    public void TestResolveModuleNameTrailingSlash()
    {
        IFS fs = FromMap(new()
        {
            ["/repo/node_modules/pkg/package.json"] = """{"name":"pkg","main":"main.js","types":"main.d.ts"}""",
            ["/repo/node_modules/pkg/main.d.ts"] = "export const x: number;",
            ["/repo/node_modules/pkg/main.js"] = "exports.x = 1;",
            ["/repo/src/file.ts"] = "",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("/repo"));
        var opts = new CompilerOptions
        {
            ModuleResolution = ModuleResolutionKind.Bundler,
            Module = ModuleKind.ESNext,
            Target = ScriptTarget.ESNext,
            TraceResolution = Tristate.TSTrue,
        };
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = opts });

        foreach (string name in (string[])["pkg", "pkg/"])
        {
            (ResolvedModule? r, _, _) = resolver.ResolveModuleName(name, File("/repo/src/file.ts"), ModuleKind.ESNext, null);
            Assert.True(r.IsResolved(), $"\"{name}\" failed to resolve");
            Assert.True(r!.ResolvedPath == CaseSensitivity.CaseSensitive.PathKey(r.ResolvedFileName.AsPath()),
                $"\"{name}\" resolved path = {r.ResolvedPath}, expected key for {r.ResolvedFileName}");
        }
    }

    [Fact]
    public void TestResolutionDataCaches()
    {
        var oldHost = new ResolutionTestInputs(FromMap(new()
        {
            ["/src/node_modules/pkg/package.json"] = """{"name":"pkg","types":"index.d.ts"}""",
            ["/src/node_modules/pkg/index.d.ts"] = "export const value: number;",
        }, CaseSensitivity.CaseSensitive), Dir("/"));
        var newHost = new ResolutionTestInputs(FromMap(new()
        {
            ["/src/node_modules/pkg/package.json"] = """{"name":"pkg","types":"index.d.ts"}""",
            ["/src/node_modules/pkg/index.d.ts"] = "export const value: number;",
            ["/new/package.json"] = """{"name":"new"}""",
            ["/missing-first/package.json"] = """{"name":"missing-first"}""",
        }, CaseSensitivity.CaseSensitive), Dir("/"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = oldHost, CompilerOptions = new CompilerOptions { Module = ModuleKind.NodeNext } });
        ResolvedModule resolved = Resolve(resolver, "pkg", "/src/index.ts", ModuleKind.CommonJS);
        Assert.True(resolved.IsResolved());
        ResolvedModule cached = Resolve(resolver, "pkg", "/src/index.ts", ModuleKind.CommonJS);
        Assert.Same(resolved, cached);

        resolver.ResolveTypeReferenceDirective("missing", File("/src/index.ts"), ModuleKind.CommonJS, null);
        OrderedMap<string, string[]?> paths = CollectionsUtil.NewOrderedMapWithSizeHint<string, string[]?>(1);
        paths.Set("alias/*", ["./*"]);
        resolver.GetParsedPatternsForPaths(new CompilerOptions { Paths = paths });
        Assert.Equal(1, resolver.ModuleResolutionCache.Size());
        Assert.Equal(1, resolver.TypeRefDirectiveResolutionCache.Size());
        Assert.Equal(1, resolver.ParsedPatternsForPaths.Size());

        ResolutionData data = resolver.GetResolutionData();
        DefaultResolver rebound = data.NewResolver(oldHost);
        Assert.Equal(0, rebound.ModuleResolutionCache.Size());
        Assert.Equal(0, rebound.TypeRefDirectiveResolutionCache.Size());
        Assert.Equal(0, rebound.ParsedPatternsForPaths.Size());

        DefaultResolver clone = data.Clone().NewResolver(newHost);
        Assert.Equal(0, clone.ModuleResolutionCache.Size());
        Assert.Equal(0, clone.TypeRefDirectiveResolutionCache.Size());
        Assert.Equal(0, clone.ParsedPatternsForPaths.Size());
        Assert.Same(resolver.GetPackageScopeForPath(Dir("/src/node_modules/pkg")), clone.GetPackageScopeForPath(Dir("/src/node_modules/pkg")));
        Assert.True(clone.GetPackageScopeForPath(Dir("/new")).Exists());
        Assert.False(resolver.GetPackageScopeForPath(Dir("/new")).Exists());
        Assert.False(resolver.GetPackageScopeForPath(Dir("/missing-first")).Exists());
        Assert.True(clone.GetPackageScopeForPath(Dir("/missing-first")).Exists());
    }

    [Theory]
    [InlineData("dynamic roots", "^/~ts-uri~/custom/ts-nul-authority/generated",
        "^/~ts-uri~/custom/ts-nul-authority/generated/~ts-uri-escape~7e74732d7572692d6573636170657e66696c65~.ts")]
    [InlineData("dynamic to disk", "c:/generated", "c:/generated/~ts-uri-escape~file.ts")]
    public void TestResolveDynamicModuleNameUsingRootDirs(string name, string targetRoot, string targetFile)
    {
        _ = name;
        const string sourceFile = "^/~ts-uri~/custom/ts-nul-authority/src/main.ts";
        IFS fs = FromMap(new()
        {
            [sourceFile] = "",
            [targetFile] = "export const value = 1;",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("^/~ts-uri~/custom/ts-nul-authority/"));
        CompilerOptions opts = BundlerESNext();
        opts.RootDirs = [Dir("^/~ts-uri~/custom/ts-nul-authority/src"), Dir(targetRoot)];

        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = opts });
        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName(
            "./~ts-uri-escape~file",
            TsPathUtil.RootedFilePathFromNormalized(sourceFile),
            ModuleKind.ESNext,
            null);
        Assert.True(resolved.IsResolved(), "expected dynamic module to resolve through rootDirs");
        Assert.Equal(File(targetFile), resolved!.ResolvedFileName);
    }

    [Fact]
    public void TestRootDirsPreservesExceptionalDynamicSegments()
    {
        const string sourceFile = "^/~ts-uri~/custom/ts-nul-authority/src/~ts-uri-escape~2e2e~/main.ts";
        const string targetFile = "^/~ts-uri~/custom/ts-nul-authority/generated/~ts-uri-escape~2e2e~/dep.ts";
        IFS fs = FromMap(new()
        {
            [sourceFile] = "",
            [targetFile] = "export const value = 1;",
            ["^/~ts-uri~/custom/ts-nul-authority/dep.ts"] = "export const wrong = 1;",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("^/~ts-uri~/custom/ts-nul-authority/"));
        CompilerOptions opts = BundlerESNext();
        opts.RootDirs = [Dir("^/~ts-uri~/custom/ts-nul-authority/src"), Dir("^/~ts-uri~/custom/ts-nul-authority/generated")];

        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = opts });
        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName("./dep", TsPathUtil.RootedFilePathFromNormalized(sourceFile), ModuleKind.ESNext, null);
        Assert.True(resolved.IsResolved() && resolved!.ResolvedFileName == File(targetFile), $"resolved file = {resolved?.ResolvedFileName}, expected {targetFile}");
    }

    [Theory]
    [InlineData("^/~ts-uri~/custom/ts-nul-authority/src/~ts-uri-escape~2e2e~/main.ts")]
    [InlineData("^/~ts-uri~/custom/ts-nul-authority/src/c:/main.ts")]
    [InlineData("^/~ts-uri~/custom/ts-nul-authority/src/^/main.ts")]
    public void TestRootDirsRejectsUnrepresentableDiskSegments(string sourceFile)
    {
        IFS fs = FromMap(new()
        {
            [sourceFile] = "",
            ["c:/dep.ts"] = "export const wrong = 1;",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("^/~ts-uri~/custom/ts-nul-authority/"));
        CompilerOptions opts = BundlerESNext();
        opts.RootDirs = [Dir("^/~ts-uri~/custom/ts-nul-authority/src"), Dir("c:/generated")];

        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = opts });
        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName("./dep", File(sourceFile), ModuleKind.ESNext, null);
        Assert.False(resolved.IsResolved(), $"unexpectedly resolved unrepresentable disk path to {resolved?.ResolvedFileName}");
    }

    [Theory]
    [InlineData("^/~ts-uri~/custom/ts-nul-authority/src/c:/main.ts", "^/~ts-uri~/custom/ts-nul-authority/generated/~ts-uri-escape~633a~/dep.ts")]
    [InlineData("^/~ts-uri~/custom/ts-nul-authority/src/^/main.ts", "^/~ts-uri~/custom/ts-nul-authority/generated/~ts-uri-escape~5e~/dep.ts")]
    public void TestRootDirsEscapesRootLikeDynamicSegments(string sourceFile, string targetFile)
    {
        IFS fs = FromMap(new()
        {
            [sourceFile] = "",
            [targetFile] = "export const value = 1;",
            ["c:/dep.ts"] = "export const wrong = 1;",
            ["^/dep.ts"] = "export const wrong = 1;",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("^/~ts-uri~/custom/ts-nul-authority/"));
        CompilerOptions opts = BundlerESNext();
        opts.RootDirs = [Dir("^/~ts-uri~/custom/ts-nul-authority/src"), Dir("^/~ts-uri~/custom/ts-nul-authority/generated")];

        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = opts });
        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName("./dep", File(sourceFile), ModuleKind.ESNext, null);
        Assert.True(resolved.IsResolved() && resolved!.ResolvedFileName == File(targetFile), $"resolved file = {resolved?.ResolvedFileName}, expected {targetFile}");
    }

    [Theory]
    [InlineData("c:/src/^/main.ts", "^/~ts-uri~/custom/ts-nul-authority/generated", "^/~ts-uri~/custom/ts-nul-authority/generated/~ts-uri-escape~5e~/dep.ts")]
    [InlineData("c:/src/c:/main.ts", "d:/generated", "d:/generated/c:/dep.ts")]
    public void TestRootDirsPreservesRelativeDiskSuffixes(string sourceFile, string targetRoot, string targetFile)
    {
        IFS fs = FromMap(new()
        {
            [sourceFile] = "",
            [targetFile] = "export const value = 1;",
            ["^/dep.ts"] = "export const wrong = 1;",
            ["c:/dep.ts"] = "export const wrong = 1;",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("c:/"));
        CompilerOptions opts = BundlerESNext();
        opts.RootDirs = [Dir("c:/src"), Dir(targetRoot)];

        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = opts });
        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName("./dep", File(sourceFile), ModuleKind.ESNext, null);
        Assert.True(resolved.IsResolved() && resolved!.ResolvedFileName == File(targetFile), $"resolved file = {resolved?.ResolvedFileName}, expected {targetFile}");
    }

    [Theory]
    [InlineData("disk to disk", "c:/src", "c:/src/^/main.ts", "d:/generated", "d:/generated/^/pkg/index.ts")]
    [InlineData("disk to dynamic", "c:/src", "c:/src/^/main.ts", "^/~ts-uri~/custom/ts-nul-authority/generated",
        "^/~ts-uri~/custom/ts-nul-authority/generated/~ts-uri-escape~5e~/pkg/index.ts")]
    [InlineData("empty suffix to dynamic", "c:/src", "c:/src/main.ts", "^/~ts-uri~/custom/ts-nul-authority/generated",
        "^/~ts-uri~/custom/ts-nul-authority/generated/index.ts")]
    [InlineData("empty suffix to disk", "^/~ts-uri~/custom/ts-nul-authority/src", "^/~ts-uri~/custom/ts-nul-authority/src/main.ts",
        "d:/generated", "d:/generated/index.ts")]
    [InlineData("literal empty segment to dynamic", "^/~ts-uri~/custom/ts-nul-authority/src",
        "^/~ts-uri~/custom/ts-nul-authority/src/~ts-uri-escape~~/main.ts", "^/~ts-uri~/custom/ts-nul-authority/generated",
        "^/~ts-uri~/custom/ts-nul-authority/generated/~ts-uri-escape~~/index.ts")]
    public void TestRootDirsPreservesRelativeDirectoryIntent(string name, string sourceRoot, string sourceFile, string targetRoot, string targetFile)
    {
        IFS fs = FromMap(new()
        {
            [sourceFile] = "",
            [targetFile] = "export const value = 1;",
            ["^/pkg/index.ts"] = "export const wrong = 1;",
            ["d:/generated.ts"] = "export const wrong = 1;",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("c:/"));
        var opts = new CompilerOptions
        {
            ModuleResolution = ModuleResolutionKind.Bundler,
            Module = ModuleKind.CommonJS,
            Target = ScriptTarget.ESNext,
            RootDirs = [Dir(sourceRoot), Dir(targetRoot)],
        };

        string moduleName = "./pkg/";
        if (name.Contains("empty suffix", StringComparison.Ordinal) || name == "literal empty segment to dynamic")
        {
            moduleName = "./";
        }
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = opts });
        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName(moduleName, File(sourceFile), ModuleKind.CommonJS, null);
        Assert.True(resolved.IsResolved() && resolved!.ResolvedFileName == File(targetFile), $"resolved file = {resolved?.ResolvedFileName}, expected {targetFile}");
    }

    [Fact]
    public void TestResolveDynamicPackageJSONPath()
    {
        const string fallbackFile = "^/~ts-uri~/custom/ts-nul-authority/node_modules/pkg/~ts-uri-escape~7e74732d7572692d6573636170657e7479706573~.d.ts";
        const string targetFile = "^/~ts-uri~/custom/ts-nul-authority/node_modules/pkg/ts3.1/~ts-uri-escape~7e74732d7572692d6573636170657e7479706573~.d.ts";
        IFS fs = FromMap(new()
        {
            ["^/~ts-uri~/custom/ts-nul-authority/src/main.ts"] = "",
            ["^/~ts-uri~/custom/ts-nul-authority/node_modules/pkg/package.json"] = """{"name":"pkg","types":"~ts-uri-escape~types.d.ts","typesVersions":{"*":{"*":["ts3.1/*"]}}}""",
            [fallbackFile] = "export const fallback: number;",
            [targetFile] = "export const value: number;",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("^/~ts-uri~/custom/ts-nul-authority/"));

        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });
        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName("pkg", File("^/~ts-uri~/custom/ts-nul-authority/src/main.ts"), ModuleKind.ESNext, null);
        Assert.True(resolved.IsResolved(), "expected dynamic package path to resolve");
        Assert.Equal(File(targetFile), resolved!.ResolvedFileName);
        Assert.True(resolved.Extension == TsPathUtil.ExtensionDts && resolved.ResolvedFileName.IsDeclarationFile(),
            $"resolved declaration was classified as extension {resolved.Extension}");
    }

    [Fact]
    public void TestResolveDynamicPackageSubpathFile()
    {
        const string sourceFile = "^/~ts-uri~/custom/ts-nul-authority/src/main.ts";
        const string targetFile = "^/~ts-uri~/custom/ts-nul-authority/node_modules/pkg/~ts-uri-escape~7e74732d7572692d6573636170657e3636366636667e~.ts";
        IFS fs = FromMap(new()
        {
            [sourceFile] = "",
            ["^/~ts-uri~/custom/ts-nul-authority/node_modules/pkg/package.json"] = """{"name":"pkg"}""",
            [targetFile] = "export const value = 1;",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("^/~ts-uri~/custom/ts-nul-authority/"));

        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });
        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName("pkg/~ts-uri-escape~666f6f~.ts", TsPathUtil.RootedFilePathFromNormalized(sourceFile), ModuleKind.ESNext, null);
        Assert.True(resolved.IsResolved() && resolved!.ResolvedFileName == File(targetFile), $"resolved file = {resolved?.ResolvedFileName}, expected {targetFile}");
    }

    [Fact]
    public void TestResolveDynamicESMPackageIndexFromReservedDirectory()
    {
        const string sourceFile = "^/~ts-uri~/custom/ts-nul-authority/src/main.ts";
        const string packageName = "~ts-uri-escape~pkg.js";
        const string packageDirectory = "^/~ts-uri~/custom/ts-nul-authority/node_modules/~ts-uri-escape~7e74732d7572692d6573636170657e706b672e6a73~";
        const string targetFile = packageDirectory + "/index.js";
        IFS fs = FromMap(new()
        {
            [sourceFile] = "",
            [packageDirectory + "/package.json"] = "{\"name\":\"" + packageName + "\"}",
            [targetFile] = "exports.value = 1;",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("^/~ts-uri~/custom/ts-nul-authority/"));

        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });
        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName(packageName, TsPathUtil.RootedFilePathFromNormalized(sourceFile), ModuleKind.ESNext, null);
        Assert.True(resolved.IsResolved() && resolved!.ResolvedFileName == File(targetFile), $"resolved file = {resolved?.ResolvedFileName}, expected {targetFile}");
    }

    [Fact]
    public void TestResolveDynamicDottedDirectory()
    {
        const string sourceFile = "^/~ts-uri~/custom/ts-nul-authority/src/main.ts";
        const string targetFile = "^/~ts-uri~/custom/ts-nul-authority/src/~ts-uri-escape~7e74732d7572692d6573636170657e6469722e6a73~/index.ts";
        IFS fs = FromMap(new()
        {
            [sourceFile] = "",
            [targetFile] = "export const value = 1;",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("^/~ts-uri~/custom/ts-nul-authority/"));
        var opts = new CompilerOptions
        {
            ModuleResolution = ModuleResolutionKind.Bundler,
            Module = ModuleKind.CommonJS,
            Target = ScriptTarget.ESNext,
        };

        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = opts });
        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName("./~ts-uri-escape~dir.js", TsPathUtil.RootedFilePathFromNormalized(sourceFile), ModuleKind.CommonJS, null);
        Assert.True(resolved.IsResolved(), "expected dotted dynamic directory to resolve");
        Assert.Equal(File(targetFile), resolved!.ResolvedFileName);
    }

    [Fact]
    public void TestResolvedModuleCarriesCaseInsensitivePath()
    {
        IFS fs = FromMap(new()
        {
            ["/Repo/node_modules/Pkg/package.json"] = """{"name":"pkg","types":"Index.d.ts"}""",
            ["/Repo/node_modules/Pkg/Index.d.ts"] = "export const x: number;",
            ["/Repo/src/file.ts"] = "",
        }, CaseSensitivity.CaseInsensitive);
        var host = new ResolutionTestInputs(fs, Dir("/Repo"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });

        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName("Pkg", File("/Repo/src/file.ts"), ModuleKind.ESNext, null);
        Assert.True(resolved.IsResolved(), "expected module to resolve");
        PathKey assertPath = CaseSensitivity.CaseInsensitive.PathKey(resolved!.ResolvedFileName.AsPath());
        Assert.Equal(assertPath, resolved.ResolvedPath);
    }

    [Fact]
    public void TestResolvedTypeReferenceDirectiveCarriesPath()
    {
        IFS fs = FromMap(new()
        {
            ["/repo/node_modules/@types/pkg/package.json"] = """{"name":"@types/pkg","types":"index.d.ts"}""",
            ["/repo/node_modules/@types/pkg/index.d.ts"] = "export const x: number;",
            ["/repo/src/file.ts"] = "",
        }, CaseSensitivity.CaseInsensitive);
        var host = new ResolutionTestInputs(fs, Dir("/repo"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });

        (ResolvedTypeReferenceDirective resolved, _) = resolver.ResolveTypeReferenceDirective("pkg", File("/repo/src/file.ts"), ModuleKind.None, null);
        Assert.True(resolved.IsResolved(), "expected type reference directive to resolve");
        PathKey expected = CaseSensitivity.CaseInsensitive.PathKey(resolved.ResolvedFileName.AsPath());
        Assert.Equal(expected, resolved.ResolvedPath);
    }

    [Fact]
    public void TestEntrypointWithCompoundContentMapperExtension()
    {
        const string packageDir = "/project/node_modules/pkg";
        IFS fs = FromMap(new()
        {
            [packageDir + "/package.json"] = """{"exports":"./blob.part.toml"}""",
            [packageDir + "/blob.part.toml"] = "",
            [packageDir + "/blob.part.d.toml.ts"] = "",
            [packageDir + "/blob.d.part.toml.ts"] = "",
        }, CaseSensitivity.CaseSensitive);
        string[] extensions = [".toml", ".part.toml"];
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions
        {
            Host = new ResolutionTestInputs(fs, Dir("/project")),
            CompilerOptions = new CompilerOptions { ModuleResolution = ModuleResolutionKind.Bundler },
            ContentMappers = new ContentMapperResolution
            {
                Extensions = extensions,
                FileMatcher = ContentMapperUtil.NewFileMatcher([new Mapper { Extensions = extensions, Include = [] }], Dir("/project"), fs.CaseSensitivity()),
            },
        });

        RootedFilePath expected = File(packageDir + "/blob.d.part.toml.ts");
        ResolvedModule resolved = Resolve(resolver, "pkg", "/project/main.ts", ModuleKind.ESNext);
        Assert.Equal(expected, resolved.ResolvedFileName);

        InfoCacheEntry? packageJson = resolver.GetPackageScopeForPath(Dir(packageDir));
        Assert.NotNull(packageJson);
        ResolvedEntrypoint[]? entrypoints = resolver.GetEntrypointsFromPackageJsonInfo(packageJson, "pkg", false);
        Assert.NotNull(entrypoints);
        Assert.Single(entrypoints);
        Assert.Equal(expected, entrypoints[0].ResolvedFileName);
    }

    [Fact]
    public void TestResolvedEntrypointCarriesPath()
    {
        IFS fs = FromMap(new()
        {
            ["/Repo/node_modules/Pkg/package.json"] = """{"name":"pkg","types":"Index.d.ts"}""",
            ["/Repo/node_modules/Pkg/Index.d.ts"] = "export const x: number;",
            ["/Repo/src/file.ts"] = "",
        }, CaseSensitivity.CaseInsensitive);
        var host = new ResolutionTestInputs(fs, Dir("/Repo"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });

        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName("Pkg", File("/Repo/src/file.ts"), ModuleKind.ESNext, null);
        Assert.True(resolved.IsResolved(), "expected module to resolve");
        InfoCacheEntry? packageJson = FirstExistingPackageJson(resolver);
        Assert.True(packageJson is not null, "expected package JSON cache entry");
        ResolvedEntrypoint[]? entrypoints = resolver.GetEntrypointsFromPackageJsonInfo(packageJson, "Pkg", false);
        Assert.True(entrypoints is { Length: 1 }, $"entrypoint count = {entrypoints?.Length ?? 0}, expected 1");
        ResolvedEntrypoint entrypoint = entrypoints![0];
        PathKey expected = CaseSensitivity.CaseInsensitive.PathKey(entrypoint.ResolvedFileName.AsPath());
        Assert.Equal(expected, entrypoint.ResolvedPath);
    }

    [Theory]
    [InlineData("logical wildcard match", """{"name":"Pkg","exports":{"./*":"./*.d.ts"}}""", "Pkg/~ts-uri-escape~value",
        "Pkg/~ts-uri-spec~7e74732d7572692d6573636170657e76616c7565~")]
    [InlineData("reserved target pattern", """{"name":"Pkg","exports":{"./*":"./~ts-uri-escape~*.d.ts"}}""", "Pkg/value", "Pkg/value")]
    [InlineData("reserved wildcard with trailer", """{"name":"Pkg","exports":{"./*":"./*-impl.d.ts"}}""", "Pkg/~ts-uri-escape~value",
        "Pkg/~ts-uri-spec~7e74732d7572692d6573636170657e76616c7565~")]
    public void TestDynamicExportPatternEntrypointUsesLogicalName(string name, string packageJSON, string importName, string moduleSpecifier)
    {
        const string sourceFile = "^/~ts-uri~/custom/ts-nul-authority/src/main.ts";
        string targetFile = "^/~ts-uri~/custom/ts-nul-authority/node_modules/Pkg/~ts-uri-escape~7e74732d7572692d6573636170657e76616c7565~.d.ts";
        if (name == "reserved wildcard with trailer")
        {
            targetFile = "^/~ts-uri~/custom/ts-nul-authority/node_modules/Pkg/~ts-uri-escape~7e74732d7572692d6573636170657e76616c75652d696d706c~.d.ts";
        }
        IFS fs = FromMap(new()
        {
            [sourceFile] = "",
            ["^/~ts-uri~/custom/ts-nul-authority/node_modules/Pkg/package.json"] = packageJSON,
            [targetFile] = "export const value: number;",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("^/~ts-uri~/custom/ts-nul-authority/"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });

        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName(importName, TsPathUtil.RootedFilePathFromNormalized(sourceFile), ModuleKind.ESNext, null);
        Assert.True(resolved.IsResolved(), "expected dynamic package export to resolve");
        InfoCacheEntry? packageJson = FirstExistingPackageJson(resolver);
        Assert.True(packageJson is not null, "expected package JSON cache entry");

        ResolvedEntrypoint[]? entrypoints = resolver.GetEntrypointsFromPackageJsonInfo(packageJson, "Pkg", false);
        Assert.True(entrypoints is { Length: 1 }, $"entrypoint count = {entrypoints?.Length ?? 0}, expected 1");
        Assert.Equal(moduleSpecifier, entrypoints![0].ModuleSpecifier.AsString());
    }

    [Fact]
    public void TestGeneratedDynamicEntrypointSpecifierResolvesEncodedFile()
    {
        const string sourceFile = "^/~ts-uri~/custom/ts-nul-authority/src/main.ts";
        const string packageFile = "^/~ts-uri~/custom/ts-nul-authority/node_modules/Pkg/~ts-uri-escape~7e74732d7572692d6573636170657e76616c7565~.d.ts";
        const string moduleSpecifier = "Pkg/~ts-uri-spec~7e74732d7572692d6573636170657e76616c7565~.d.ts";
        IFS fs = FromMap(new()
        {
            [sourceFile] = "",
            ["^/~ts-uri~/custom/ts-nul-authority/node_modules/Pkg/package.json"] = """{"name":"Pkg"}""",
            [packageFile] = "export const value: number;",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("^/~ts-uri~/custom/ts-nul-authority/"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });

        _ = resolver.ResolveModuleName("Pkg", TsPathUtil.RootedFilePathFromNormalized(sourceFile), ModuleKind.ESNext, null);
        InfoCacheEntry? packageJson = FirstExistingPackageJson(resolver);
        Assert.True(packageJson is not null, "expected package JSON cache entry");
        ResolvedEntrypoint[]? entrypoints = resolver.GetEntrypointsFromPackageJsonInfo(packageJson, "Pkg", true);
        Assert.True(entrypoints is { Length: 1 } && entrypoints[0].ModuleSpecifier.AsString() == moduleSpecifier,
            $"entrypoints = {Describe(entrypoints)}, expected {moduleSpecifier}");

        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName(moduleSpecifier, TsPathUtil.RootedFilePathFromNormalized(sourceFile), ModuleKind.ESNext, null);
        Assert.True(resolved.IsResolved() && resolved!.ResolvedFileName == File(packageFile), $"resolved file = {resolved?.ResolvedFileName}, expected {packageFile}");
    }

    private static string Describe(ResolvedEntrypoint[]? entrypoints)
    {
        if (entrypoints is null)
        {
            return "[]";
        }
        var parts = new string[entrypoints.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            parts[i] = entrypoints[i].ModuleSpecifier.AsString() + " -> " + entrypoints[i].ResolvedFileName.AsString();
        }
        return "[" + string.Join(", ", parts) + "]";
    }

    [Fact]
    public void TestDynamicEntrypointsEncodePhysicalPackageNameAndRootLikePath()
    {
        const string sourceFile = "^/~ts-uri~/custom/ts-nul-authority/src/main.ts";
        const string physicalPackageName = "~ts-uri-escape~7e74732d7572692d6573636170657e706b672e6a73~";
        const string sourcePackageName = "~ts-uri-spec~7e74732d7572692d6573636170657e706b672e6a73~";
        const string packageDirectory = "^/~ts-uri~/custom/ts-nul-authority/node_modules/" + physicalPackageName;
        const string targetFile = packageDirectory + "/~ts-uri-escape~633a~/value.d.ts";
        const string moduleSpecifier = sourcePackageName + "/~ts-uri-spec~633a~/value.d.ts";
        IFS fs = FromMap(new()
        {
            [sourceFile] = "",
            [packageDirectory + "/package.json"] = """{"name":"~ts-uri-escape~pkg.js"}""",
            [targetFile] = "export const value: number;",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("^/~ts-uri~/custom/ts-nul-authority/"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });

        _ = resolver.ResolveModuleName(sourcePackageName, TsPathUtil.RootedFilePathFromNormalized(sourceFile), ModuleKind.ESNext, null);
        InfoCacheEntry? packageJson = FirstExistingPackageJson(resolver);
        Assert.True(packageJson is not null, "expected package JSON cache entry");
        ResolvedEntrypoint[]? entrypoints = resolver.GetEntrypointsFromPackageJsonInfo(packageJson, physicalPackageName, true);
        Assert.True(entrypoints is { Length: 1 } && entrypoints[0].ModuleSpecifier.AsString() == moduleSpecifier,
            $"entrypoints = {Describe(entrypoints)}, expected {moduleSpecifier}");
        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName(moduleSpecifier, TsPathUtil.RootedFilePathFromNormalized(sourceFile), ModuleKind.ESNext, null);
        Assert.True(resolved.IsResolved() && resolved!.ResolvedFileName == File(targetFile),
            $"generated module specifier resolved to {resolved?.ResolvedFileName}, expected {targetFile}");
    }

    [Fact]
    public void TestDynamicExportPatternPreservesStaticSourcePrefix()
    {
        const string sourceFile = "^/~ts-uri~/custom/ts-nul-authority/src/main.ts";
        const string packageDirectory = "^/~ts-uri~/custom/ts-nul-authority/node_modules/Pkg";
        const string targetFile = packageDirectory + "/foo.d.ts";
        const string moduleSpecifier = "Pkg/~ts-uri-escape~prefix/foo";
        IFS fs = FromMap(new()
        {
            [sourceFile] = "",
            [packageDirectory + "/package.json"] = """{"name":"Pkg","exports":{"./~ts-uri-escape~prefix/*":"./*.d.ts"}}""",
            [targetFile] = "export const value: number;",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("^/~ts-uri~/custom/ts-nul-authority/"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });

        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName(moduleSpecifier, TsPathUtil.RootedFilePathFromNormalized(sourceFile), ModuleKind.ESNext, null);
        Assert.True(resolved.IsResolved(), "expected static reserved-prefix export to resolve");
        InfoCacheEntry? packageJson = FirstExistingPackageJson(resolver);
        Assert.True(packageJson is not null, "expected package JSON cache entry");
        ResolvedEntrypoint[]? entrypoints = resolver.GetEntrypointsFromPackageJsonInfo(packageJson, "Pkg", false);
        Assert.True(entrypoints is { Length: 1 } && entrypoints[0].ModuleSpecifier.AsString() == moduleSpecifier,
            $"entrypoints = {Describe(entrypoints)}, expected {moduleSpecifier}");
    }

    [Fact]
    public void TestDynamicExportPatternKeepsPackageForRootLikeMatch()
    {
        const string sourceFile = "^/~ts-uri~/custom/ts-nul-authority/src/main.ts";
        const string packageDirectory = "^/~ts-uri~/custom/ts-nul-authority/node_modules/Pkg";
        const string targetFile = packageDirectory + "/~ts-uri-escape~633a~/value.d.ts";
        const string moduleSpecifier = "Pkg/~ts-uri-spec~633a~/value";
        IFS fs = FromMap(new()
        {
            [sourceFile] = "",
            [packageDirectory + "/package.json"] = """{"name":"Pkg","exports":{"./*":"./*.d.ts"}}""",
            [targetFile] = "export const value: number;",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("^/~ts-uri~/custom/ts-nul-authority/"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });

        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName(moduleSpecifier, TsPathUtil.RootedFilePathFromNormalized(sourceFile), ModuleKind.ESNext, null);
        Assert.True(resolved.IsResolved(), "expected root-like dynamic export to resolve");
        InfoCacheEntry? packageJson = FirstExistingPackageJson(resolver);
        Assert.True(packageJson is not null, "expected package JSON cache entry");
        ResolvedEntrypoint[]? entrypoints = resolver.GetEntrypointsFromPackageJsonInfo(packageJson, "Pkg", false);
        Assert.True(entrypoints is { Length: 1 } && entrypoints[0].ModuleSpecifier.AsString() == moduleSpecifier,
            $"entrypoints = {Describe(entrypoints)}, expected {moduleSpecifier}");
    }

    [Fact]
    public void TestDynamicEntrypointsPreserveCaseDistinctFiles()
    {
        const string sourceFile = "^/~ts-uri~/custom/ts-nul-authority/src/main.ts";
        const string packageDirectory = "^/~ts-uri~/custom/ts-nul-authority/node_modules/Pkg";
        IFS fs = new CaseInsensitiveViewFS(FromMap(new()
        {
            [sourceFile] = "",
            [packageDirectory + "/package.json"] = """{"name":"Pkg","types":"Foo.d.ts"}""",
            [packageDirectory + "/Foo.d.ts"] = "export const upper: number;",
            [packageDirectory + "/foo.d.ts"] = "export const lower: number;",
        }, CaseSensitivity.CaseSensitive));
        var host = new ResolutionTestInputs(fs, Dir("^/~ts-uri~/custom/ts-nul-authority/"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });

        _ = resolver.ResolveModuleName("Pkg", TsPathUtil.RootedFilePathFromNormalized(sourceFile), ModuleKind.ESNext, null);
        InfoCacheEntry? packageJson = FirstExistingPackageJson(resolver);
        Assert.True(packageJson is not null, "expected package JSON cache entry");
        ResolvedEntrypoint[]? entrypoints = resolver.GetEntrypointsFromPackageJsonInfo(packageJson, "Pkg", true);
        Assert.True(entrypoints is { Length: 2 }, $"entrypoint count = {entrypoints?.Length ?? 0}, expected 2");
    }

    [Fact]
    public void TestDiskExportPatternKeepsReservedPrefixLiteral()
    {
        const string targetFile = "/repo/node_modules/pkg/~ts-uri-escape~666f6f~.d.ts";
        IFS fs = FromMap(new()
        {
            ["/repo/src/main.ts"] = "",
            ["/repo/node_modules/pkg/package.json"] = """{"name":"pkg","exports":{"./*":"./*.d.ts"}}""",
            [targetFile] = "export const value: number;",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("/repo"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });

        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName("pkg/~ts-uri-escape~666f6f~", File("/repo/src/main.ts"), ModuleKind.ESNext, null);
        Assert.True(resolved.IsResolved(), "expected disk package export to resolve");
        InfoCacheEntry? packageJson = FirstExistingPackageJson(resolver);
        ResolvedEntrypoint[]? entrypoints = resolver.GetEntrypointsFromPackageJsonInfo(packageJson!, "pkg", false);
        Assert.True(entrypoints is { Length: 1 } && entrypoints[0].ModuleSpecifier.AsString() == "pkg/~ts-uri-escape~666f6f~",
            $"entrypoints = {Describe(entrypoints)}, expected literal reserved-prefix entrypoint");
    }

    [Fact]
    public void TestDynamicExportPatternUnderExceptionalParent()
    {
        const string sourceFile = "^/~ts-uri~/custom/ts-nul-authority/work/~ts-uri-escape~2e2e~/src/main.ts";
        const string packageDirectory = "^/~ts-uri~/custom/ts-nul-authority/work/~ts-uri-escape~2e2e~/node_modules/Pkg";
        const string targetFile = packageDirectory + "/foo.d.ts";
        IFS fs = FromMap(new()
        {
            [sourceFile] = "",
            [packageDirectory + "/package.json"] = """{"name":"Pkg","exports":{"./*":"./*.d.ts"}}""",
            [targetFile] = "export const value: number;",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("^/~ts-uri~/custom/ts-nul-authority/"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });

        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName("Pkg/foo", TsPathUtil.RootedFilePathFromNormalized(sourceFile), ModuleKind.ESNext, null);
        Assert.True(resolved.IsResolved(), "expected dynamic package export to resolve");
        InfoCacheEntry? packageJson = FirstExistingPackageJson(resolver);
        Assert.True(packageJson is not null, "expected package JSON cache entry");

        ResolvedEntrypoint[]? entrypoints = resolver.GetEntrypointsFromPackageJsonInfo(packageJson, "Pkg", false);
        Assert.True(entrypoints is { Length: 1 } && entrypoints[0].ModuleSpecifier.AsString() == "Pkg/foo",
            $"entrypoints = {Describe(entrypoints)}, expected logical Pkg/foo entrypoint");
    }

    [Fact]
    public void TestDynamicExportPatternWithEmptyMatch()
    {
        const string sourceFile = "^/~ts-uri~/custom/ts-nul-authority/src/main.ts";
        const string packageDirectory = "^/~ts-uri~/custom/ts-nul-authority/node_modules/Pkg";
        const string targetFile = packageDirectory + "/index.d.ts";
        IFS fs = FromMap(new()
        {
            [sourceFile] = "",
            [packageDirectory + "/package.json"] = """{"name":"Pkg","exports":{"./foo/*":"./index*.d.ts"}}""",
            [targetFile] = "export const value: number;",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("^/~ts-uri~/custom/ts-nul-authority/"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });

        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName("Pkg/foo/", TsPathUtil.RootedFilePathFromNormalized(sourceFile), ModuleKind.ESNext, null);
        Assert.True(resolved.IsResolved(), "expected empty wildcard package export to resolve");
        InfoCacheEntry? packageJson = FirstExistingPackageJson(resolver);
        Assert.True(packageJson is not null, "expected package JSON cache entry");
        ResolvedEntrypoint[]? entrypoints = resolver.GetEntrypointsFromPackageJsonInfo(packageJson, "Pkg", false);
        Assert.True(entrypoints is { Length: 1 }, $"entrypoint count = {entrypoints?.Length ?? 0}, expected 1");
        string generated = entrypoints![0].ModuleSpecifier.AsString();
        (resolved, _, _) = resolver.ResolveModuleName(generated, TsPathUtil.RootedFilePathFromNormalized(sourceFile), ModuleKind.ESNext, null);
        Assert.True(resolved.IsResolved() && resolved!.ResolvedFileName == File(targetFile),
            $"generated module specifier {generated} resolved to {resolved?.ResolvedFileName}, expected {targetFile}");
    }

    [Fact]
    public void TestUnaddressableEmptyExportPatternIsNotAnEntrypoint()
    {
        const string sourceFile = "^/~ts-uri~/custom/ts-nul-authority/src/main.ts";
        const string packageDirectory = "^/~ts-uri~/custom/ts-nul-authority/node_modules/Pkg";
        IFS fs = FromMap(new()
        {
            [sourceFile] = "",
            [packageDirectory + "/package.json"] = """{"name":"Pkg","exports":{"./*":"./index*.d.ts"}}""",
            [packageDirectory + "/index.d.ts"] = "export const value: number;",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("^/~ts-uri~/custom/ts-nul-authority/"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });

        _ = resolver.ResolveModuleName("Pkg", TsPathUtil.RootedFilePathFromNormalized(sourceFile), ModuleKind.ESNext, null);
        InfoCacheEntry? packageJson = FirstExistingPackageJson(resolver);
        Assert.True(packageJson is not null, "expected package JSON cache entry");
        ResolvedEntrypoint[]? entrypoints = resolver.GetEntrypointsFromPackageJsonInfo(packageJson, "Pkg", false);
        Assert.True(entrypoints is null || entrypoints.Length == 0,
            $"entrypoints = {Describe(entrypoints)}, expected unaddressable empty wildcard match to be omitted");
    }

    [Fact]
    public void TestResolverRejectsMismatchedPackageJsonCacheCaseSensitivity()
    {
        IFS fs = FromMap(new(), CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("/repo"));
        Assert.Throws<InvalidOperationException>(() => ModuleUtil.NewResolverWithOptions(
            host,
            new CompilerOptions(),
            default,
            "",
            new ResolverOptions { PackageJsonCache = PackageJsonUtil.NewInfoCache(CaseSensitivity.CaseInsensitive) }));
    }

    [Fact]
    public void TestResolveModuleNameBlockedByNullExport()
    {
        IFS fs = FromMap(new()
        {
            ["/repo/node_modules/pkg/package.json"] = """{"name":"pkg","exports":{".":null}}""",
            ["/repo/src/file.ts"] = "",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("/repo"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });

        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName("pkg", File("/repo/src/file.ts"), ModuleKind.ESNext, null);
        Assert.False(resolved.IsResolved(), $"expected null export to remain unresolved, got {resolved?.ResolvedFileName}");
        Assert.True(resolved!.ResolvedPath.AsString() == "", $"unresolved module has path {resolved.ResolvedPath}");
    }

    [Fact]
    public void TestResolveModuleNameExportTargetWithTrailingSlashDoesNotResolveAsFile()
    {
        IFS fs = FromMap(new()
        {
            ["/repo/node_modules/pkg/package.json"] = """{"name":"pkg","exports":{".":"./index.d.ts/"}}""",
            ["/repo/node_modules/pkg/index.d.ts"] = "export const x: number;",
            ["/repo/src/file.ts"] = "",
        }, CaseSensitivity.CaseSensitive);
        var host = new ResolutionTestInputs(fs, Dir("/repo"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });

        (ResolvedModule? resolved, _, _) = resolver.ResolveModuleName("pkg", File("/repo/src/file.ts"), ModuleKind.ESNext, null);
        Assert.False(resolved.IsResolved(), $"expected directory-only export target to remain unresolved, got {resolved?.ResolvedFileName}");
    }

    /// <summary>
    /// Go: <c>blockingFS</c> — wraps a vfs.FS and forces FileExists calls for <c>targetPath</c> to block on
    /// <c>gate</c> until released. Each caller signals <c>arrived</c> when it reaches the gate. This is used to
    /// deterministically reproduce the `package.json` info-cache insert race described in
    /// https://github.com/microsoft/TypeScript/tsc/issues/3526.
    /// </summary>
    private sealed class BlockingFS(IFS inner, RootedFilePath targetPath) : ForwardingFS(inner)
    {
        public readonly ManualResetEventSlim Gate = new(false);
        public readonly SemaphoreSlim Arrived = new(0); // each blocked thread releases one count

        public override bool FileExists(RootedFilePath path)
        {
            if (path == targetPath)
            {
                Arrived.Release();
                Gate.Wait();
            }
            return Inner.FileExists(path);
        }
    }

    /// <summary>
    /// Go: <c>flipFileExistsFS</c> — wraps a vfs.FS and returns false for the first FileExists call to
    /// <c>targetPath</c>, then true for the second. Both calls signal arrival then block until released via their
    /// respective gates. ReadFile for the target path also signals arrival then blocks, so the "file doesn't exist"
    /// Set completes before the "file exists" Set (reproducing the LoadOrStore race).
    /// </summary>
    private sealed class FlipFileExistsFS(IFS inner, RootedFilePath targetPath) : ForwardingFS(inner)
    {
        private int _callCount;
        public readonly ManualResetEventSlim FirstArrived = new(false);
        public readonly ManualResetEventSlim SecondArrived = new(false);
        public readonly ManualResetEventSlim FirstGate = new(false);
        public readonly ManualResetEventSlim SecondGate = new(false);
        public readonly ManualResetEventSlim ReadArrived = new(false);
        public readonly ManualResetEventSlim ReadGate = new(false);

        public override bool FileExists(RootedFilePath path)
        {
            if (path == targetPath)
            {
                int n = Interlocked.Increment(ref _callCount);
                if (n == 1)
                {
                    FirstArrived.Set();
                    FirstGate.Wait();
                    return false; // first caller: simulate "file not yet visible"
                }
                if (n == 2)
                {
                    SecondArrived.Set();
                    SecondGate.Wait();
                    return Inner.FileExists(path); // second caller: file is visible
                }
            }
            return Inner.FileExists(path);
        }

        public override (string contents, bool ok) ReadFile(RootedFilePath path)
        {
            if (path == targetPath)
            {
                ReadArrived.Set();
                ReadGate.Wait();
            }
            return Inner.ReadFile(path);
        }
    }

    /// <summary>Go: <c>waitForSignal</c> — converts deadlocks into deterministic test failures.</summary>
    private static void WaitForSignal(ManualResetEventSlim signal, string description) =>
        Assert.True(signal.Wait(SignalTimeout), "timed out waiting for " + description);

    private static void WaitForSignal(SemaphoreSlim signal, string description) =>
        Assert.True(signal.Wait(SignalTimeout), "timed out waiting for " + description);

    /// <summary>
    /// Regression test for https://github.com/microsoft/TypeScript/tsc/issues/3526.
    /// Two threads resolve the same package via specifiers that differ only by a trailing slash (`pkg` and `pkg/`).
    /// A blocking FS holds both at the `FileExists` check for `package.json` — after each has confirmed a
    /// `package.json` info-cache miss but before either has called `Set`. When released, both proceed to
    /// `LoadOrStore` and one of them loses; the loser must still load the package's `types`.
    /// </summary>
    [Fact]
    public async Task TestResolveModuleNameTrailingSlashRace()
    {
        const string pkgJSONPath = "/repo/node_modules/pkg/package.json";
        var files = new Dictionary<string, string>
        {
            // `types` points at a file that is not discoverable through any fallback path: there is no `index.*` and
            // no `main`.
            [pkgJSONPath] = """{"name":"pkg","types":"./typings/index.d.ts"}""",
            ["/repo/node_modules/pkg/typings/index.d.ts"] = "export const x: number;",
            // Distinct containing files so each `ResolveModuleName` call has a unique module-resolution-cache key.
            ["/repo/src/a/file.ts"] = "",
            ["/repo/src/b/file.ts"] = "",
        };
        var fs = new BlockingFS(FromMap(files, CaseSensitivity.CaseSensitive), File(pkgJSONPath));
        var host = new ResolutionTestInputs(fs, Dir("/repo"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });

        var tasks = new List<Task<(string name, bool resolved)>>();
        foreach (string name in (string[])["pkg", "pkg/"])
        {
            string containingFile = name.EndsWith('/') ? "/repo/src/b/file.ts" : "/repo/src/a/file.ts";
            tasks.Add(Task.Factory.StartNew(() =>
            {
                (ResolvedModule? r, _, _) = resolver.ResolveModuleName(name, TsPathUtil.RootedFilePathFromNormalized(containingFile), ModuleKind.ESNext, null);
                return (name, r.IsResolved());
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
        }

        // Wait for both threads to reach the FileExists gate, guaranteeing both have observed a package.json
        // info-cache miss.
        WaitForSignal(fs.Arrived, "first FileExists gate arrival");
        WaitForSignal(fs.Arrived, "second FileExists gate arrival");
        fs.Gate.Set();

        (string name, bool resolved)[] results = await Task.WhenAll(tasks).WaitAsync(SignalTimeout, TestContext.Current.CancellationToken);
        foreach ((string name, bool resolved) in results)
        {
            Assert.True(resolved, $"\"{name}\" failed to resolve");
        }
    }

    /// <summary>
    /// Regression test for https://github.com/microsoft/TypeScript/tsc/issues/1290.
    /// Two threads resolve `pkg/sub` concurrently; the first stores a nil-Contents cache entry for the root package
    /// and the second's `Set` returns it. The `typesVersions` lookup must skip the nil-Contents entry.
    /// </summary>
    [Fact]
    public async Task TestResolveSubpathNilContentsRace()
    {
        const string rootPkgJSON = "/repo/node_modules/pkg/package.json";
        var files = new Dictionary<string, string>
        {
            [rootPkgJSON] = """{"name":"pkg","version":"1.0.0"}""",
            ["/repo/node_modules/pkg/sub/index.d.ts"] = "export declare const sub: number;",
            ["/repo/node_modules/pkg/sub/index.js"] = "exports.sub = 1;",
            ["/repo/src/a/file.ts"] = "",
            ["/repo/src/b/file.ts"] = "",
        };
        var fs = new FlipFileExistsFS(FromMap(files, CaseSensitivity.CaseSensitive), File(rootPkgJSON));
        var host = new ResolutionTestInputs(fs, Dir("/repo"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });

        int panicked = 0;
        var tasks = new List<Task<(string containingFile, bool resolved)>>();
        // Two threads both resolve "pkg/sub". Each calls getPackageJsonInfo for the root package directory, reaching
        // FileExists for rootPkgJSON.
        foreach (string containingFile in (string[])["/repo/src/a/file.ts", "/repo/src/b/file.ts"])
        {
            tasks.Add(Task.Factory.StartNew(() =>
            {
                bool resolved = false;
                try
                {
                    (ResolvedModule? r, _, _) = resolver.ResolveModuleName("pkg/sub", TsPathUtil.RootedFilePathFromNormalized(containingFile), ModuleKind.ESNext, null);
                    resolved = r.IsResolved();
                }
                catch (Exception)
                {
                    Interlocked.Exchange(ref panicked, 1);
                }
                return (containingFile, resolved);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
        }

        // Phase 1: Wait for both threads to reach FileExists for the root package.json.
        WaitForSignal(fs.FirstArrived, "first root package.json FileExists arrival");
        WaitForSignal(fs.SecondArrived, "second root package.json FileExists arrival");

        // Phase 2: Release the first FileExists caller (returns false); it stores a nil-Contents entry.
        fs.FirstGate.Set();

        // Phase 3: Release the second FileExists caller (returns true); it proceeds to ReadFile.
        fs.SecondGate.Set();

        // Phase 4: Wait for the second thread to reach ReadFile, then release. Its Set (LoadOrStore) returns the
        // stale nil-Contents entry.
        WaitForSignal(fs.ReadArrived, "root package.json ReadFile arrival");
        fs.ReadGate.Set();

        (string containingFile, bool resolved)[] results = await Task.WhenAll(tasks).WaitAsync(SignalTimeout, TestContext.Current.CancellationToken);
        Assert.True(panicked == 0, "resolver panicked due to nil Contents dereference in loadModuleFromSpecificNodeModulesDirectory");
        foreach ((string containingFile, bool resolved) in results)
        {
            Assert.True(resolved, $"\"{containingFile}\" failed to resolve pkg/sub");
        }
    }

    [Theory]
    [InlineData("file in package", "/a/node_modules/b/lib/index.d.ts", false, "/a/node_modules/b")]
    [InlineData("file in scoped package", "/a/node_modules/@scope/b/lib/index.d.ts", false, "/a/node_modules/@scope/b")]
    [InlineData("folder subpath", "/a/node_modules/b/lib/File", true, "/a/node_modules/b")]
    [InlineData("folder subpath scoped", "/a/node_modules/@scope/b/lib/File", true, "/a/node_modules/@scope/b")]
    [InlineData("package root folder", "/a/node_modules/b", true, "/a/node_modules/b")]
    [InlineData("scoped package root folder", "/a/node_modules/@scope/b", true, "/a/node_modules/@scope/b")]
    [InlineData("package root interpreted as file", "/a/node_modules/b", false, "/a/node_modules")]
    [InlineData("scoped package root interpreted as file", "/a/node_modules/@scope/b", false, "/a/node_modules/@scope")]
    // A bare scope directory has no package name; must not panic (https://github.com/microsoft/TypeScript/tsc/issues/4373).
    [InlineData("scope-only folder", "/a/node_modules/@scope", true, "/a/node_modules/@scope")]
    [InlineData("types scope-only folder", "/a/node_modules/@types", true, "/a/node_modules/@types")]
    [InlineData("not in node_modules", "/a/src/index.ts", false, "")]
    public void TestNodeModulePackageRoot(string name, string path, bool isFolder, string want)
    {
        _ = name;
        RootedDirectoryPath got;
        if (isFolder)
        {
            got = ModuleUtil.NodeModulePackageRootForDirectory(TsPathUtil.RootedDirectoryPathFromNormalized(path));
        }
        else
        {
            got = ModuleUtil.NodeModulePackageRootForFile(TsPathUtil.RootedFilePathFromNormalized(path));
        }
        Assert.Equal(Dir(want), got);
    }

    /// <summary>
    /// Regression test for https://github.com/microsoft/TypeScript/tsc/issues/4478.
    /// While resolving a package with peerDependencies, two threads look up the peer package's package.json
    /// concurrently; the first caches a nil-Contents entry and the second receives that stale entry from `Set`. The
    /// resolver must not dereference the peer package.json contents unless the entry actually exists.
    /// </summary>
    [Fact]
    public async Task TestResolvePeerDependencyNilContentsRace()
    {
        const string peerPkgJSON = "/repo/node_modules/peer/package.json";
        var files = new Dictionary<string, string>
        {
            ["/repo/node_modules/pkg/package.json"] = """{"name":"pkg","version":"1.0.0","types":"index.d.ts","peerDependencies":{"peer":"*"}}""",
            ["/repo/node_modules/pkg/index.d.ts"] = "export declare const x: number;",
            [peerPkgJSON] = """{"name":"peer","version":"2.0.0"}""",
            ["/repo/src/a/file.ts"] = "",
            ["/repo/src/b/file.ts"] = "",
        };
        var fs = new FlipFileExistsFS(FromMap(files, CaseSensitivity.CaseSensitive), File(peerPkgJSON));
        var host = new ResolutionTestInputs(fs, Dir("/repo"));
        DefaultResolver resolver = ModuleUtil.NewResolver(new ResolverOptions { Host = host, CompilerOptions = BundlerESNext() });

        int panicked = 0;
        var tasks = new List<Task<(string containingFile, bool resolved)>>();
        foreach (string containingFile in (string[])["/repo/src/a/file.ts", "/repo/src/b/file.ts"])
        {
            tasks.Add(Task.Factory.StartNew(() =>
            {
                bool resolved = false;
                try
                {
                    (ResolvedModule? r, _, _) = resolver.ResolveModuleName("pkg", TsPathUtil.RootedFilePathFromNormalized(containingFile), ModuleKind.ESNext, null);
                    resolved = r.IsResolved();
                }
                catch (Exception)
                {
                    Interlocked.Exchange(ref panicked, 1);
                }
                return (containingFile, resolved);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
        }

        WaitForSignal(fs.FirstArrived, "first peer package.json FileExists arrival");
        WaitForSignal(fs.SecondArrived, "second peer package.json FileExists arrival");
        fs.FirstGate.Set();
        Task<(string containingFile, bool resolved)> first = await Task.WhenAny(tasks).WaitAsync(SignalTimeout, TestContext.Current.CancellationToken);
        (string containingFile, bool resolved) firstResult = await first;
        fs.SecondGate.Set();
        WaitForSignal(fs.ReadArrived, "peer package.json ReadFile arrival");
        fs.ReadGate.Set();

        (string containingFile, bool resolved)[] results = await Task.WhenAll(tasks).WaitAsync(SignalTimeout, TestContext.Current.CancellationToken);
        Assert.True(panicked == 0, "resolver panicked due to nil Contents dereference in readPackageJsonPeerDependencies");
        Assert.True(firstResult.resolved, $"\"{firstResult.containingFile}\" failed to resolve pkg");
        foreach ((string containingFile, bool resolved) in results)
        {
            Assert.True(resolved, $"\"{containingFile}\" failed to resolve pkg");
        }
    }
}
