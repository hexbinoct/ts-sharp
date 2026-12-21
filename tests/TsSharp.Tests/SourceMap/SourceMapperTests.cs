// Ported from TypeScript v7.1.2: tsc/internal/sourcemap/source_mapper_test.go (+ C# cases)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Core;
using TsSharp.Scanning;
using TsSharp.SourceMap;
using TsSharp.TsPath;
using Xunit;
using static TsSharp.SourceMap.SourceMapUtil;

namespace TsSharp.Tests.SourceMapTests;

public class SourceMapperTests
{
    private sealed class SourceMapperTestHost : Host
    {
        public readonly Dictionary<RootedFilePath, string> files = [];

        public SourceMapperTestHost(params ReadOnlySpan<(string name, string text)> files)
        {
            foreach ((string name, string text) in files)
            {
                this.files[(RootedFilePath)name] = text;
            }
        }

        public CaseSensitivity CaseSensitivity() => global::TsSharp.TsPath.CaseSensitivity.CaseSensitive;

        public ECMALineInfo? GetECMALineInfo(RootedFilePath fileName)
        {
            if (!files.TryGetValue(fileName, out string? text))
            {
                return null;
            }
            return CreateECMALineInfo(text, CoreUtil.ComputeECMALineStarts(text));
        }

        public (string text, bool ok) ReadFile(RootedFilePath fileName)
        {
            bool ok = files.TryGetValue(fileName, out string? text);
            return (text ?? "", ok);
        }
    }

    private static RootedFilePath F(string s) => (RootedFilePath)s;

    private static DocumentPosition Pos(string fileName, int pos) => new(F(fileName), pos);

    [Fact]
    public void TestSourceMapperPreservesEmptySourceEntries()
    {
        var host = new SourceMapperTestHost(
            ("/project/out/out.d.ts", "generated"),
            ("/project/src/real.ts", "source"));
        DocumentPositionMapper? mapper = ConvertDocumentToSourceMapper(
            host,
            """{"version":3,"file":"out.d.ts","sourceRoot":"../src","sources":["","real.ts"],"names":[],"mappings":"ACAA"}""",
            F("/project/out/out.d.ts.map"));
        Assert.NotNull(mapper);
        Assert.Equal(Pos("/project/src/real.ts", 0), mapper.GetSourcePosition(Pos("/project/out/out.d.ts", 0)));
        Assert.Equal(Pos("/project/out/out.d.ts", 0), mapper.GetGeneratedPosition(Pos("/project/src/real.ts", 0)));
    }

    [Fact]
    public void TestSourceMapperResolvesEmptySourceToSourceRoot()
    {
        var host = new SourceMapperTestHost(
            ("/project/out/out.d.ts", "generated"),
            ("/project/src", "source"));
        DocumentPositionMapper? mapper = ConvertDocumentToSourceMapper(
            host,
            """{"version":3,"file":"out.d.ts","sourceRoot":"../src","sources":[""],"names":[],"mappings":"AAAA"}""",
            F("/project/out/out.d.ts.map"));
        Assert.NotNull(mapper);
        Assert.Equal(Pos("/project/src", 0), mapper.GetSourcePosition(Pos("/project/out/out.d.ts", 0)));
    }

    [Fact]
    public void TestSourceMapperResolvesEmptySourceToMapURLWithoutSourceRoot()
    {
        var host = new SourceMapperTestHost(
            ("/project/out/out.d.ts", "generated"),
            ("/project/out/out.d.ts.map", "source"));
        DocumentPositionMapper? mapper = ConvertDocumentToSourceMapper(
            host,
            """{"version":3,"file":"out.d.ts","sources":[""],"names":[],"mappings":"AAAA"}""",
            F("/project/out/out.d.ts.map"));
        Assert.NotNull(mapper);
        Assert.Equal(Pos("/project/out/out.d.ts.map", 0), mapper.GetSourcePosition(Pos("/project/out/out.d.ts", 0)));
    }

    public static IEnumerable<TheoryDataRow<string, string, string, string>> EmptySourceRootCases()
    {
        (string name, string source, string fileName)[] tests =
        [
            ("empty source", "", "/project/out/out.d.ts.map"),
            ("relative source", "a.ts", "/project/out/a.ts"),
            ("parent-relative source", "../src/a.ts", "/project/src/a.ts"),
            ("missing source", "missing.ts", ""),
        ];
        (string name, string field)[] roots =
        [
            ("absent", ""),
            ("empty", "\"sourceRoot\":\"\","),
        ];
        foreach ((string name, string source, string fileName) in tests)
        {
            foreach ((string rootName, string field) in roots)
            {
                yield return new TheoryDataRow<string, string, string, string>(name + "/" + rootName, source, fileName, field);
            }
        }
    }

    [Theory]
    [MemberData(nameof(EmptySourceRootCases))]
    public void TestSourceMapperTreatsEmptySourceRootAsAbsent(string name, string source, string fileName, string rootField)
    {
        _ = name;
        var host = new SourceMapperTestHost(
            ("/project/out/out.d.ts", "generated"),
            ("/project/out/out.d.ts.map", "map-relative empty source"),
            ("/project/out/a.ts", "map-relative source"),
            ("/project/src/a.ts", "parent-relative source"),
            ("/", "unrelated root"),
            ("/a.ts", "unrelated root source"),
            ("/missing.ts", "unrelated root source"));
        DocumentPositionMapper? mapper = ConvertDocumentToSourceMapper(
            host,
            "{\"version\":3,\"file\":\"out.d.ts\"," + rootField + "\"sources\":[\"" + source + "\"],\"names\":[],\"mappings\":\"AAAA\"}",
            F("/project/out/out.d.ts.map"));
        Assert.NotNull(mapper);
        DocumentPosition? sourcePosition = mapper.GetSourcePosition(Pos("/project/out/out.d.ts", 0));
        if (fileName == "")
        {
            Assert.Null(sourcePosition);
            return;
        }
        Assert.Equal(Pos(fileName, 0), sourcePosition);
        Assert.Equal(Pos("/project/out/out.d.ts", 0), mapper.GetGeneratedPosition(Pos(fileName, 0)));
    }

    [Fact]
    public void TestSourceMapperPrefixesAbsoluteSourceWithNonemptySourceRoot()
    {
        var host = new SourceMapperTestHost(
            ("/project/out/out.d.ts", "generated"),
            ("/project/src/actual/a.ts", "prefixed source"),
            ("/actual/a.ts", "unprefixed source"));
        DocumentPositionMapper? mapper = ConvertDocumentToSourceMapper(
            host,
            """{"version":3,"file":"out.d.ts","sourceRoot":"../src","sources":["/actual/a.ts"],"names":[],"mappings":"AAAA"}""",
            F("/project/out/out.d.ts.map"));
        Assert.NotNull(mapper);
        Assert.Equal(Pos("/project/src/actual/a.ts", 0), mapper.GetSourcePosition(Pos("/project/out/out.d.ts", 0)));
    }

    [Fact]
    public void TestSourceMapperRetainsDuplicateSourceIndices()
    {
        var host = new SourceMapperTestHost(
            ("/project/out/out.d.ts", "generated"),
            ("/project/src", "source"));
        DocumentPositionMapper? mapper = ConvertDocumentToSourceMapper(
            host,
            """{"version":3,"file":"out.d.ts","sourceRoot":"../src","sources":["",""],"names":[],"mappings":"AAAA"}""",
            F("/project/out/out.d.ts.map"));
        Assert.NotNull(mapper);
        Assert.Equal(Pos("/project/out/out.d.ts", 0), mapper.GetGeneratedPosition(Pos("/project/src", 0)));
    }

    [Fact]
    public void TestSourceMapperPreservesNullSourceEntries()
    {
        var host = new SourceMapperTestHost(
            ("/project/out/out.d.ts", "generated"),
            ("/project/out/real.ts", "source"));
        DocumentPositionMapper? mapper = ConvertDocumentToSourceMapper(
            host,
            """{"version":3,"file":"out.d.ts","sources":[null,"real.ts"],"names":[],"mappings":"ACAA"}""",
            F("/project/out/out.d.ts.map"));
        Assert.NotNull(mapper);
        Assert.Equal(Pos("/project/out/real.ts", 0), mapper.GetSourcePosition(Pos("/project/out/out.d.ts", 0)));

        DocumentPositionMapper? nullMapper = ConvertDocumentToSourceMapper(
            host,
            """{"version":3,"file":"out.d.ts","sources":[null],"names":[],"mappings":"AAAA"}""",
            F("/project/out/out.d.ts.map"));
        Assert.NotNull(nullMapper);
        Assert.Null(nullMapper.GetSourcePosition(Pos("/project/out/out.d.ts", 0)));
    }

    [Fact]
    public void TestSourceMapperIgnoresOutOfRangeSourceIndex()
    {
        DocumentPositionMapper? mapper = ConvertDocumentToSourceMapper(
            new SourceMapperTestHost(),
            """{"version":3,"file":"out.d.ts","sources":["real.ts"],"names":[],"mappings":"ACAA"}""",
            F("/project/out/out.d.ts.map"));
        Assert.NotNull(mapper);
        Assert.Null(mapper.GetSourcePosition(Pos("/project/out/out.d.ts", 0)));
    }

    [Fact]
    public void TestSourceMapperIgnoresSourceURLSuffix()
    {
        var host = new SourceMapperTestHost(("/project/out/out.d.ts", "generated"));
        DocumentPositionMapper? mapper = ConvertDocumentToSourceMapper(
            host,
            """{"version":3,"file":"out.d.ts","sources":["https://example.com/source.ts?version=1"],"names":[],"mappings":"AAAA"}""",
            F("/project/out/out.d.ts.map"));
        Assert.NotNull(mapper);
        Assert.Null(mapper.GetSourcePosition(Pos("/project/out/out.d.ts", 0)));
    }

    [Fact]
    public void TestSourceMapperIgnoresExternalMapURLSuffix()
    {
        const string generatedFile = "/project/out/out.d.ts";
        var host = new SourceMapperTestHost(
            (generatedFile, "declare const value: number;\n//# sourceMappingURL=https://example.com/out.d.ts.map?version=1"));
        Assert.Null(GetDocumentPositionMapper(host, F(generatedFile)));
    }

    [Theory]
    [InlineData("out.d.ts.map", "", false)]
    [InlineData("data:", "", true)]
    [InlineData("data:text/plain;base64,e30=", "", true)]
    [InlineData("data:application/json;charset=", "", true)]
    [InlineData("data:application/json;charset=x", "", true)]
    [InlineData("data:application/json;charset=ut", "", true)]
    [InlineData("data:application/json;charset=utf", "", true)]
    [InlineData("data:application/json;charset=utf-", "", true)]
    [InlineData("data:application/json;charset=utf-8", "", true)]
    [InlineData("data:application/json;charset=utf-8;", "", true)]
    [InlineData("data:application/json;charset=ascii;base64,e30=", "", true)]
    [InlineData("data:application/json;charset=utf-8;base64,e30=!", "", true)]
    [InlineData("data:application/json;base64,e30=", "e30=", true)]
    [InlineData("data:application/json;charset=utf-8;base64,e30=", "e30=", true)]
    [InlineData("data:application/json;charset=UtF-8;base64,e30=", "e30=", true)]
    public void TestTryParseBase64Url(string url, string payload, bool matched)
    {
        (string actualPayload, bool actualMatched) = TryParseBase64Url(url);
        Assert.Equal(payload, actualPayload);
        Assert.Equal(matched, actualMatched);
    }

    [Fact]
    public void TestSourceMapperSkipsMalformedDataURL()
    {
        const string generatedFile = "/project/out/out.d.ts";
        var host = new SourceMapperTestHost(
            (generatedFile, "declare const value: number;\n//# sourceMappingURL=data:application/json;charset=x"),
            ("/project/out/src.ts", "export const value = 0;"));
        Assert.Null(GetDocumentPositionMapper(host, F(generatedFile)));

        host.files[F(generatedFile + ".map")] = """{"version":3,"file":"out.d.ts","sources":["src.ts"],"names":[],"mappings":"AAAA"}""";
        DocumentPositionMapper? mapper = GetDocumentPositionMapper(host, F(generatedFile));
        Assert.NotNull(mapper);
        Assert.Equal(Pos("/project/out/src.ts", 0), mapper.GetSourcePosition(Pos(generatedFile, 0)));
    }

    // ---- C# additions ----

    [Fact]
    public void InlineBase64DataURL_IsDecoded()
    {
        const string generatedFile = "/project/out/out.js";
        Generator gen = NewGenerator("out.js", "", (RootedDirectoryPath)"/project/out", global::TsSharp.TsPath.CaseSensitivity.CaseSensitive);
        int sourceIndex = gen.AddSource(F("/project/src/a.ts"));
        Assert.Null(gen.AddSourceMapping(1, 2, sourceIndex, 0, 4));
        string js = "line0\n  x;\n//# sourceMappingURL=" + gen.Base64DataURL();
        var host = new SourceMapperTestHost(
            (generatedFile, js),
            ("/project/src/a.ts", "let x;"));
        DocumentPositionMapper? mapper = GetDocumentPositionMapper(host, F(generatedFile));
        Assert.NotNull(mapper);
        Assert.Equal(Pos("/project/src/a.ts", 4), mapper.GetSourcePosition(Pos(generatedFile, 8)));
        Assert.Equal(Pos(generatedFile, 8), mapper.GetGeneratedPosition(Pos("/project/src/a.ts", 4)));
    }

    [Fact]
    public void TryGetSourceMappingURL_FindsTrailingComment()
    {
        string text = "a;\n//# sourceMappingURL=a.js.map  \n\n  \r\n";
        Assert.Equal("a.js.map", TryGetSourceMappingURL(CreateECMALineInfo(text, CoreUtil.ComputeECMALineStarts(text))));
        string other = "a;\n//# sourceMappingURL=a.js.map\nfoo();\n";
        Assert.Equal("", TryGetSourceMappingURL(CreateECMALineInfo(other, CoreUtil.ComputeECMALineStarts(other))));
        Assert.Equal("", TryGetSourceMappingURL(null));
    }

    [Fact]
    public void ComputePositionOfLineAndUTF16Character_ClampsAndStepsByCodePoint()
    {
        string text = "ab\n\U0001F600c\n";
        int[] lineStarts = CoreUtil.ComputeECMALineStarts(text);
        Assert.Equal(0, ScannerUtil.ComputePositionOfLineAndUTF16Character(lineStarts, 0, 0, text, false));
        Assert.Equal(1, ScannerUtil.ComputePositionOfLineAndUTF16Character(lineStarts, 0, 1, text, false));
        // A character offset inside a surrogate pair lands after the pair, as Go's rune-stepping scan does.
        Assert.Equal(5, ScannerUtil.ComputePositionOfLineAndUTF16Character(lineStarts, 1, 1, text, false));
        Assert.Equal(6, ScannerUtil.ComputePositionOfLineAndUTF16Character(lineStarts, 1, 3, text, false));
        // allowEdits clamps the line and the character.
        Assert.Equal(lineStarts[^1], ScannerUtil.ComputePositionOfLineAndUTF16Character(lineStarts, 99, 0, text, true));
        Assert.Equal(0, ScannerUtil.ComputePositionOfLineAndUTF16Character(lineStarts, -1, 0, text, true));
        Assert.Equal(7, ScannerUtil.ComputePositionOfLineAndUTF16Character(lineStarts, 1, 99, text, true));
        Assert.ThrowsAny<Exception>(() => ScannerUtil.ComputePositionOfLineAndUTF16Character(lineStarts, 1, 99, text, false));
        Assert.ThrowsAny<Exception>(() => ScannerUtil.ComputePositionOfLineAndUTF16Character(lineStarts, 9, 0, text, false));
    }
}
