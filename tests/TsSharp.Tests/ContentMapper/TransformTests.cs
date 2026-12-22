// Ported from TypeScript v7.1.2: tsc/internal/contentmapper/transform_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using TsSharp.Ast;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.SpanMapping;
using TsSharp.TsPath;
using Xunit;

namespace TsSharp.Tests.ContentMapping;

public sealed class TransformTests
{
    private static SourceFileParseOptions Options(string fileName) => new()
    {
        FileName = TsPathUtil.RootedFilePathFromNormalized(fileName),
        PathKey = TsPathUtil.PathKeyFromCanonical(fileName),
    };

    [Fact]
    public void TestParseResultSupplementalFileExtensions()
    {
        SpanMap mappings = SpanMapUtil.New(null);
        var result = new Result
        {
            VirtualExtension = ".ts",
            Mappings = mappings,
            Supplemental =
            [
                new MappedResult { VirtualExtension = ".js", Mappings = mappings },
                new MappedResult { VirtualExtension = ".jsx", Mappings = mappings },
                new MappedResult { VirtualExtension = ".ts", Mappings = mappings },
                new MappedResult { VirtualExtension = ".tsx", Mappings = mappings },
                new MappedResult { VirtualExtension = ".mts", Mappings = mappings },
                new MappedResult { VirtualExtension = ".cts", Mappings = mappings },
                new MappedResult { VirtualExtension = ".json", Mappings = mappings },
            ],
        };
        var (files, err) = ContentMapperUtil.ParseResult(
            Options("/component.astro"),
            "",
            new Mapper { Extensions = [".astro"], Name = "mapper" },
            "transform-identity",
            result);
        Assert.Null(err);
        Assert.Equal("transform-identity", files.Canonical.ContentMapperTransformIdentity());
        SourceFile[] canonicalSupplementals = files.Canonical.SupplementalSourceFiles();
        Assert.Equal(files.Supplemental.Length, canonicalSupplementals.Length);

        (string fileName, ScriptKind scriptKind)[] expected =
        [
            ("/component.astro.0.js", ScriptKind.JS),
            ("/component.astro.1.jsx", ScriptKind.JSX),
            ("/component.astro.2.ts", ScriptKind.TS),
            ("/component.astro.3.tsx", ScriptKind.TSX),
            ("/component.astro.4.mts", ScriptKind.TS),
            ("/component.astro.5.cts", ScriptKind.TS),
            ("/component.astro.6.json", ScriptKind.JSON),
        ];
        Assert.Equal(expected.Length, files.Supplemental.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i].fileName, files.Supplemental[i].FileName().AsString());
            Assert.Equal(TsPathUtil.PathKeyFromCanonical(expected[i].fileName), files.Supplemental[i].PathKey());
            Assert.Equal(expected[i].scriptKind, files.Supplemental[i].ScriptKind);
            Assert.Equal("transform-identity", files.Supplemental[i].ContentMapperTransformIdentity());
            Assert.Same(files.Supplemental[i], canonicalSupplementals[i]);
            Assert.Same(files.Canonical, files.Supplemental[i].CanonicalSourceFile());
        }
    }

    [Fact]
    public void TestParseResultAllowsSupplementalModules()
    {
        SpanMap mappings = SpanMapUtil.New(null);
        var (files, err) = ContentMapperUtil.ParseResult(
            Options("/component.astro"),
            "",
            new Mapper { Extensions = [".astro"], Name = "mapper" },
            "",
            new Result
            {
                Text = "export {};",
                VirtualExtension = ".ts",
                Mappings = mappings,
                Supplemental = [new MappedResult { Text = "export const value = 1;", VirtualExtension = ".mts", Mappings = mappings }],
            });
        Assert.Null(err);
        Assert.True(AstUtil.IsExternalModule(files.Supplemental[0]));
    }

    [Fact]
    public void TestParseResultDoesNotLeakCanonicalModuleForcingToSupplementals()
    {
        SpanMap mappings = SpanMapUtil.New(null);
        var (files, err) = ContentMapperUtil.ParseResult(
            Options("/component.astro"),
            "",
            new Mapper { Name = "mapper" },
            "",
            new Result
            {
                Text = "const canonical = 1;",
                VirtualExtension = ".mts",
                Mappings = mappings,
                Supplemental = [new MappedResult { Text = "const supplemental = 1;", VirtualExtension = ".ts", Mappings = mappings }],
            });
        Assert.Null(err);
        Assert.True(files.Canonical.ParseOptions().ExternalModuleIndicatorOptions.Force);
        Assert.False(files.Supplemental[0].ParseOptions().ExternalModuleIndicatorOptions.Force);
    }
}
