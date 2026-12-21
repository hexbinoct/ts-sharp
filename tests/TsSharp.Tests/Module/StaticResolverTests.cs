// Ported from TypeScript v7.1.2: tsc/internal/module/staticresolver_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Xunit;
using static TsSharp.Tests.Module.ModuleTestUtil;

namespace TsSharp.Tests.Module;

public class StaticResolverTests
{
    [Fact]
    public void TestStaticResolver()
    {
        IFS fs = FromMap(new()
        {
            ["/repo/node_modules/fallback/package.json"] = """{"name":"fallback","types":"index.d.ts"}""",
            ["/repo/node_modules/fallback/index.d.ts"] = "export {};",
        }, CaseSensitivity.CaseSensitive);
        DefaultResolver fallback = ModuleUtil.NewResolver(new ResolverOptions
        {
            Host = new ResolutionTestInputs(fs, Dir("/repo")),
            CompilerOptions = new CompilerOptions
            {
                Module = ModuleKind.ESNext,
                ModuleResolution = ModuleResolutionKind.Bundler,
            },
        });
        ModuleKind esm = ModuleKind.ESNext;
        (StaticResolutions? resolutions, Exception? err) = StaticResolutions.NewStaticResolutions(
            [
                new StaticResolutionEntry { ModuleName = "provided", Result = new ResolvedModule { ResolvedFileName = File("/global.d.ts") } },
                new StaticResolutionEntry { ModuleName = "provided", ContainingDirectory = Dir("/repo/src"), Result = new ResolvedModule { ResolvedFileName = File("/directory.d.ts") } },
                new StaticResolutionEntry { ModuleName = "provided", ResolutionMode = esm, Result = new ResolvedModule { ResolvedFileName = File("/esm.d.ts") } },
                new StaticResolutionEntry { ModuleName = "provided", ContainingDirectory = Dir("/repo/src"), ResolutionMode = esm, Result = new ResolvedModule { ResolvedFileName = File("/directory-esm.d.ts") } },
                new StaticResolutionEntry { ModuleName = "unresolved" },
            ],
            true,
            Dir("/repo"),
            CaseSensitivity.CaseSensitive);
        Assert.Null(err);
        StaticResolver resolver = StaticResolver.NewStaticResolver(fallback, resolutions!);

        (string name, string containingFile, ModuleKind mode, string resolvedFileName)[] tests =
        [
            ("provided", "/repo/src/index.ts", ModuleKind.ESNext, "/directory-esm.d.ts"),
            ("provided", "/repo/src/index.ts", ModuleKind.CommonJS, "/directory.d.ts"),
            ("provided", "/repo/other/index.ts", ModuleKind.ESNext, "/esm.d.ts"),
            ("provided", "/repo/other/index.ts", ModuleKind.CommonJS, "/global.d.ts"),
            ("fallback", "/repo/src/index.ts", ModuleKind.ESNext, "/repo/node_modules/fallback/index.d.ts"),
            ("unresolved", "/repo/src/index.ts", ModuleKind.ESNext, ""),
        ];
        foreach ((string name, string containingFile, ModuleKind mode, string resolvedFileName) in tests)
        {
            (ResolvedModule? result, _, Exception? resolveErr) = resolver.ResolveModuleName(name, File(containingFile), mode, null);
            Assert.Null(resolveErr);
            if (resolvedFileName == "")
            {
                Assert.Null(result);
            }
            else
            {
                Assert.Equal(File(resolvedFileName), result!.ResolvedFileName);
            }
        }
    }
}
