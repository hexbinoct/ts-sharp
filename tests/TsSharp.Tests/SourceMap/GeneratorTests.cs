// Ported from TypeScript v7.1.2: tsc/internal/sourcemap/generator_test.go (+ C# VLQ/JSON cases)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.SourceMap;
using TsSharp.TsPath;
using Xunit;
using static TsSharp.SourceMap.SourceMapUtil;

namespace TsSharp.Tests.SourceMapTests;

public class GeneratorTests
{
    private static Generator NewGen() => NewGenerator("main.js", "/", (RootedDirectoryPath)"/", CaseSensitivity.CaseInsensitive);

    private static RootedFilePath F(string s) => (RootedFilePath)s;

    private static void NilError(Exception? err) => Assert.Null(err);

    private static void AssertError(Exception? err, string message)
    {
        Assert.NotNull(err);
        Assert.Equal(message, err.Message);
    }

    // Go: assert.DeepEqual(t, sourceMap, &RawSourceMap{...})
    private static void AssertRawSourceMap(RawSourceMap actual, string[] sources, string mappings, string[] names, string?[]? sourcesContent)
    {
        Assert.Equal(3, actual.Version);
        Assert.Equal("main.js", actual.File);
        Assert.Equal("/", actual.SourceRoot);
        Assert.Equal(sources, actual.Sources);
        Assert.Equal(mappings, actual.Mappings);
        Assert.Equal(names, actual.Names);
        Assert.Equal(sourcesContent, actual.SourcesContent);
    }

    [Fact]
    public void TestSourceMapGenerator_Empty()
    {
        Generator gen = NewGen();
        RawSourceMap sourceMap = gen.RawSourceMap();
        AssertRawSourceMap(sourceMap, [], "", [], null);
    }

    [Fact]
    public void TestSourceMapGenerator_Empty_Serialized()
    {
        Generator gen = NewGen();
        string actual = gen.String();
        string expected = """{"version":3,"file":"main.js","sourceRoot":"/","sources":[],"names":[],"mappings":""}""";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void TestSourceMapGenerator_AddSource()
    {
        Generator gen = NewGen();
        int sourceIndex = gen.AddSource(F("/main.ts"));
        RawSourceMap sourceMap = gen.RawSourceMap();
        Assert.Equal(0, sourceIndex);
        AssertRawSourceMap(sourceMap, ["main.ts"], "", [], null);
    }

    [Fact]
    public void TestSourceMapGenerator_SetSourceContent()
    {
        Generator gen = NewGen();
        int sourceIndex = gen.AddSource(F("/main.ts"));
        string sourceContent = "foo";
        NilError(gen.SetSourceContent(sourceIndex, sourceContent));
        RawSourceMap sourceMap = gen.RawSourceMap();
        Assert.Equal(0, sourceIndex);
        AssertRawSourceMap(sourceMap, ["main.ts"], "", [], [sourceContent]);
    }

    [Fact]
    public void TestSourceMapGenerator_SetSourceContent_ForSecondSourceOnly()
    {
        Generator gen = NewGen();
        gen.AddSource(F("/skipped.ts"));
        int sourceIndex = gen.AddSource(F("/main.ts"));
        string sourceContent = "foo";
        NilError(gen.SetSourceContent(sourceIndex, sourceContent));
        RawSourceMap sourceMap = gen.RawSourceMap();
        Assert.Equal(1, sourceIndex);
        AssertRawSourceMap(sourceMap, ["skipped.ts", "main.ts"], "", [], [null, sourceContent]);
    }

    [Fact]
    public void TestSourceMapGenerator_SetSourceContent_SourceIndexOutOfRange()
    {
        Generator gen = NewGen();
        AssertError(gen.SetSourceContent(-1, ""), "sourceIndex is out of range");
        AssertError(gen.SetSourceContent(0, ""), "sourceIndex is out of range");
    }

    [Fact]
    public void TestSourceMapGenerator_SetSourceContent_ForSecondSourceOnly_Serialized()
    {
        Generator gen = NewGen();
        gen.AddSource(F("/skipped.ts"));
        int sourceIndex = gen.AddSource(F("/main.ts"));
        string sourceContent = "foo";
        NilError(gen.SetSourceContent(sourceIndex, sourceContent));
        string actual = gen.String();
        string expected = """{"version":3,"file":"main.js","sourceRoot":"/","sources":["skipped.ts","main.ts"],"names":[],"mappings":"","sourcesContent":[null,"foo"]}""";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void TestSourceMapGenerator_AddName()
    {
        Generator gen = NewGen();
        int nameIndex = gen.AddName("foo");
        RawSourceMap sourceMap = gen.RawSourceMap();
        Assert.Equal(0, nameIndex);
        AssertRawSourceMap(sourceMap, [], "", ["foo"], null);
    }

    [Fact]
    public void TestSourceMapGenerator_AddGeneratedMapping()
    {
        Generator gen = NewGen();
        NilError(gen.AddGeneratedMapping(0, 0));
        RawSourceMap sourceMap = gen.RawSourceMap();
        AssertRawSourceMap(sourceMap, [], "A", [], null);
    }

    [Fact]
    public void TestSourceMapGenerator_AddGeneratedMapping_ReplacesPendingSourceMapping()
    {
        Generator gen = NewGen();
        int sourceIndex = gen.AddSource(F("/main.ts"));
        NilError(gen.AddSourceMapping(0, 0, sourceIndex, 0, 0));
        NilError(gen.AddGeneratedMapping(0, 0));
        RawSourceMap sourceMap = gen.RawSourceMap();
        Assert.Equal("A", sourceMap.Mappings);
    }

    [Fact]
    public void TestSourceMapGenerator_AddGeneratedMapping_IsNotReplacedBySourceMapping()
    {
        Generator gen = NewGen();
        int sourceIndex = gen.AddSource(F("/main.ts"));
        NilError(gen.AddGeneratedMapping(0, 0));
        NilError(gen.AddSourceMapping(0, 0, sourceIndex, 0, 0));
        RawSourceMap sourceMap = gen.RawSourceMap();
        Assert.Equal("A", sourceMap.Mappings);
    }

    [Fact]
    public void TestSourceMapGenerator_AddGeneratedMapping_OnSecondLineOnly()
    {
        Generator gen = NewGen();
        NilError(gen.AddGeneratedMapping(1, 0));
        RawSourceMap sourceMap = gen.RawSourceMap();
        AssertRawSourceMap(sourceMap, [], ";A", [], null);
    }

    [Fact]
    public void TestSourceMapGenerator_AddSourceMapping()
    {
        Generator gen = NewGen();
        int sourceIndex = gen.AddSource(F("/main.ts"));
        NilError(gen.AddSourceMapping(0, 0, sourceIndex, 0, 0));
        RawSourceMap sourceMap = gen.RawSourceMap();
        AssertRawSourceMap(sourceMap, ["main.ts"], "AAAA", [], null);
    }

    [Fact]
    public void TestSourceMapGenerator_AddSourceMapping_NextGeneratedCharacter()
    {
        Generator gen = NewGen();
        int sourceIndex = gen.AddSource(F("/main.ts"));
        NilError(gen.AddSourceMapping(0, 0, sourceIndex, 0, 0));
        NilError(gen.AddSourceMapping(0, 1, sourceIndex, 0, 0));
        RawSourceMap sourceMap = gen.RawSourceMap();
        AssertRawSourceMap(sourceMap, ["main.ts"], "AAAA,CAAA", [], null);
    }

    [Fact]
    public void TestSourceMapGenerator_AddSourceMapping_NextGeneratedAndSourceCharacter()
    {
        Generator gen = NewGen();
        int sourceIndex = gen.AddSource(F("/main.ts"));
        NilError(gen.AddSourceMapping(0, 0, sourceIndex, 0, 0));
        NilError(gen.AddSourceMapping(0, 1, sourceIndex, 0, 1));
        RawSourceMap sourceMap = gen.RawSourceMap();
        AssertRawSourceMap(sourceMap, ["main.ts"], "AAAA,CAAC", [], null);
    }

    [Fact]
    public void TestSourceMapGenerator_AddSourceMapping_NextGeneratedLine()
    {
        Generator gen = NewGen();
        int sourceIndex = gen.AddSource(F("/main.ts"));
        NilError(gen.AddSourceMapping(0, 0, sourceIndex, 0, 0));
        NilError(gen.AddSourceMapping(1, 0, sourceIndex, 0, 0));
        RawSourceMap sourceMap = gen.RawSourceMap();
        AssertRawSourceMap(sourceMap, ["main.ts"], "AAAA;AAAA", [], null);
    }

    [Fact]
    public void TestSourceMapGenerator_AddSourceMapping_PreviousSourceCharacter()
    {
        Generator gen = NewGen();
        int sourceIndex = gen.AddSource(F("/main.ts"));
        NilError(gen.AddSourceMapping(0, 0, sourceIndex, 0, 1));
        NilError(gen.AddSourceMapping(0, 1, sourceIndex, 0, 0));
        RawSourceMap sourceMap = gen.RawSourceMap();
        AssertRawSourceMap(sourceMap, ["main.ts"], "AAAC,CAAD", [], null);
    }

    [Fact]
    public void TestSourceMapGenerator_AddNamedSourceMapping()
    {
        Generator gen = NewGen();
        int sourceIndex = gen.AddSource(F("/main.ts"));
        int nameIndex = gen.AddName("foo");
        NilError(gen.AddNamedSourceMapping(0, 0, sourceIndex, 0, 0, nameIndex));
        RawSourceMap sourceMap = gen.RawSourceMap();
        AssertRawSourceMap(sourceMap, ["main.ts"], "AAAAA", ["foo"], null);
    }

    [Fact]
    public void TestSourceMapGenerator_AddNamedSourceMapping_WithPreviousName()
    {
        Generator gen = NewGen();
        int sourceIndex = gen.AddSource(F("/main.ts"));
        int nameIndex1 = gen.AddName("foo");
        int nameIndex2 = gen.AddName("bar");
        NilError(gen.AddNamedSourceMapping(0, 0, sourceIndex, 0, 0, nameIndex2));
        NilError(gen.AddNamedSourceMapping(0, 1, sourceIndex, 0, 0, nameIndex1));
        RawSourceMap sourceMap = gen.RawSourceMap();
        AssertRawSourceMap(sourceMap, ["main.ts"], "AAAAC,CAAAD", ["foo", "bar"], null);
    }

    [Fact]
    public void TestSourceMapGenerator_AddGeneratedMapping_GeneratedLineCannotBacktrack()
    {
        Generator gen = NewGen();
        NilError(gen.AddGeneratedMapping(1, 0));
        AssertError(gen.AddGeneratedMapping(0, 0), "generatedLine cannot backtrack");
    }

    [Fact]
    public void TestSourceMapGenerator_AddGeneratedMapping_GeneratedCharacterCannotBeNegative()
    {
        Generator gen = NewGen();
        NilError(gen.AddGeneratedMapping(0, 0));
        AssertError(gen.AddGeneratedMapping(0, -1), "generatedCharacter cannot be negative");
    }

    [Fact]
    public void TestSourceMapGenerator_AddSourceMapping_GeneratedLineCannotBacktrack()
    {
        Generator gen = NewGen();
        int sourceIndex = gen.AddSource(F("/main.ts"));
        NilError(gen.AddSourceMapping(1, 0, sourceIndex, 0, 0));
        AssertError(gen.AddSourceMapping(0, 0, sourceIndex, 0, 0), "generatedLine cannot backtrack");
    }

    [Fact]
    public void TestSourceMapGenerator_AddSourceMapping_GeneratedCharacterCannotBeNegative()
    {
        Generator gen = NewGen();
        int sourceIndex = gen.AddSource(F("/main.ts"));
        NilError(gen.AddSourceMapping(0, 0, sourceIndex, 0, 0));
        AssertError(gen.AddSourceMapping(0, -1, sourceIndex, 0, 0), "generatedCharacter cannot be negative");
    }

    [Fact]
    public void TestSourceMapGenerator_AddSourceMapping_SourceIndexIsOutOfRange()
    {
        Generator gen = NewGen();
        AssertError(gen.AddSourceMapping(0, 0, -1, 0, 0), "sourceIndex is out of range");
        AssertError(gen.AddSourceMapping(0, 0, 0, 0, 0), "sourceIndex is out of range");
    }

    [Fact]
    public void TestSourceMapGenerator_AddSourceMapping_SourceLineCannotBeNegative()
    {
        Generator gen = NewGen();
        int sourceIndex = gen.AddSource(F("/main.ts"));
        AssertError(gen.AddSourceMapping(0, 0, sourceIndex, -1, 0), "sourceLine cannot be negative");
    }

    [Fact]
    public void TestSourceMapGenerator_AddSourceMapping_SourceCharacterCannotBeNegative()
    {
        Generator gen = NewGen();
        int sourceIndex = gen.AddSource(F("/main.ts"));
        AssertError(gen.AddSourceMapping(0, 0, sourceIndex, 0, -1), "sourceCharacter cannot be negative");
    }

    [Fact]
    public void TestSourceMapGenerator_AddNamedSourceMapping_GeneratedLineCannotBacktrack()
    {
        Generator gen = NewGen();
        int sourceIndex = gen.AddSource(F("/main.ts"));
        int nameIndex = gen.AddName("foo");
        NilError(gen.AddNamedSourceMapping(1, 0, sourceIndex, 0, 0, nameIndex));
        AssertError(gen.AddNamedSourceMapping(0, 0, sourceIndex, 0, 0, nameIndex), "generatedLine cannot backtrack");
    }

    [Fact]
    public void TestSourceMapGenerator_AddNamedSourceMapping_GeneratedCharacterCannotBeNegative()
    {
        Generator gen = NewGen();
        int sourceIndex = gen.AddSource(F("/main.ts"));
        int nameIndex = gen.AddName("foo");
        NilError(gen.AddNamedSourceMapping(0, 0, sourceIndex, 0, 0, nameIndex));
        AssertError(gen.AddNamedSourceMapping(0, -1, sourceIndex, 0, 0, nameIndex), "generatedCharacter cannot be negative");
    }

    [Fact]
    public void TestSourceMapGenerator_AddNamedSourceMapping_SourceIndexIsOutOfRange()
    {
        Generator gen = NewGen();
        int nameIndex = gen.AddName("foo");
        AssertError(gen.AddNamedSourceMapping(0, 0, -1, 0, 0, nameIndex), "sourceIndex is out of range");
        AssertError(gen.AddNamedSourceMapping(0, 0, 0, 0, 0, nameIndex), "sourceIndex is out of range");
    }

    [Fact]
    public void TestSourceMapGenerator_AddNamedSourceMapping_SourceLineCannotBeNegative()
    {
        Generator gen = NewGen();
        int nameIndex = gen.AddName("foo");
        int sourceIndex = gen.AddSource(F("/main.ts"));
        AssertError(gen.AddNamedSourceMapping(0, 0, sourceIndex, -1, 0, nameIndex), "sourceLine cannot be negative");
    }

    [Fact]
    public void TestSourceMapGenerator_AddNamedSourceMapping_SourceCharacterCannotBeNegative()
    {
        Generator gen = NewGen();
        int nameIndex = gen.AddName("foo");
        int sourceIndex = gen.AddSource(F("/main.ts"));
        AssertError(gen.AddNamedSourceMapping(0, 0, sourceIndex, 0, -1, nameIndex), "sourceCharacter cannot be negative");
    }

    [Fact]
    public void TestSourceMapGenerator_AddNamedSourceMapping_NameIndexIsOutOfRange()
    {
        Generator gen = NewGen();
        int sourceIndex = gen.AddSource(F("/main.ts"));
        AssertError(gen.AddNamedSourceMapping(0, 0, sourceIndex, 0, 0, -1), "nameIndex is out of range");
        AssertError(gen.AddNamedSourceMapping(0, 0, sourceIndex, 0, 0, 0), "nameIndex is out of range");
    }

    // ---- C# additions: VLQ round trips, JSON escaping, data URL ----

    [Theory]
    [InlineData(0, "A")]
    [InlineData(1, "C")]
    [InlineData(-1, "D")]
    [InlineData(15, "e")]
    [InlineData(16, "gB")]
    [InlineData(-16, "hB")]
    [InlineData(1000, "w+B")]
    [InlineData(int.MaxValue, "+/////D")]
    [InlineData(-int.MaxValue, "//////D")]
    public void VLQ_EncodesKnownValues(int value, string expected)
    {
        Generator gen = NewGen();
        NilError(gen.AddGeneratedMapping(0, value < 0 ? 0 : value));
        if (value >= 0)
        {
            Assert.Equal(expected, gen.RawSourceMap().Mappings);
        }
        // Decoding the expected digits as a generated-character delta yields the value back.
        (Mapping? m, bool done) = DecodeMappings(expected + ",A").Next();
        if (value >= 0)
        {
            Assert.False(done);
            Assert.Equal(value, m!.GeneratedCharacter);
        }
        else
        {
            // A negative first generated character is rejected by the decoder.
            Assert.True(done);
        }
    }

    [Fact]
    public void VLQ_RoundTripThroughGeneratorAndDecoder()
    {
        Generator gen = NewGen();
        int[] sourceIndices = [gen.AddSource(F("/a.ts")), gen.AddSource(F("/b.ts")), gen.AddSource(F("/c.ts"))];
        int[] nameIndices = [gen.AddName("x"), gen.AddName("y")];
        var expected = new List<(int gl, int gc, int si, int sl, int sc, int ni)>();
        var random = new Random(12345);
        int line = 0;
        int character = 0;
        for (int i = 0; i < 2000; i++)
        {
            if (random.Next(5) == 0)
            {
                line += random.Next(1, 3);
                character = 0;
            }
            character += random.Next(1, 500);
            int si = sourceIndices[random.Next(sourceIndices.Length)];
            int sl = random.Next(0, 100000);
            int sc = random.Next(0, 100000);
            switch (random.Next(3))
            {
                case 0:
                    NilError(gen.AddGeneratedMapping(line, character));
                    expected.Add((line, character, MissingSource, MissingLineOrColumn, MissingUTF16Column, MissingName));
                    break;
                case 1:
                    NilError(gen.AddSourceMapping(line, character, si, sl, sc));
                    expected.Add((line, character, si, sl, sc, MissingName));
                    break;
                default:
                    int ni = nameIndices[random.Next(nameIndices.Length)];
                    NilError(gen.AddNamedSourceMapping(line, character, si, sl, sc, ni));
                    expected.Add((line, character, si, sl, sc, ni));
                    break;
            }
        }
        MappingsDecoder decoder = DecodeMappings(gen.RawSourceMap().Mappings);
        var actual = new List<(int, int, int, int, int, int)>();
        foreach (Mapping m in decoder.Values())
        {
            actual.Add((m.GeneratedLine, m.GeneratedCharacter, m.SourceIndex, m.SourceLine, m.SourceCharacter, m.NameIndex));
        }
        Assert.Null(decoder.Error());
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            (int gl, int gc, int si, int sl, int sc, int ni) = expected[i];
            (int agl, int agc, int asi, int asl, int asc, int ani) = actual[i];
            Assert.Equal((gl, gc), (agl, agc));
            if (si == MissingSource)
            {
                Assert.Equal(MissingSource, asi);
                continue;
            }
            Assert.Equal((si, sl, sc), (asi, asl, asc));
            // A mapping without a name inherits no name; with a name it decodes the same index.
            Assert.Equal(ni, ani);
        }
    }

    [Fact]
    public void Json_EscapesLikeGoJsonV2()
    {
        Generator gen = NewGenerator("a\"b\\c<d>&e\u2028\u00e9\U0001F600.js", "", (RootedDirectoryPath)"/", CaseSensitivity.CaseSensitive);
        int sourceIndex = gen.AddSource(F("/x.ts"));
        NilError(gen.SetSourceContent(sourceIndex, "\b\f\n\r\t\u0001\u001f\ud800z\udc00"));
        string actual = gen.String();
        string expected = "{\"version\":3,\"file\":\"a\\\"b\\\\c<d>&e\u2028\u00e9\U0001F600.js\",\"sources\":[\"x.ts\"],\"names\":[],\"mappings\":\"\",\"sourcesContent\":[\"\\b\\f\\n\\r\\t\\u0001\\u001f\uFFFDz\uFFFD\"]}";
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Base64DataURL_EncodesUtf8Json()
    {
        Generator gen = NewGenerator("\u00e9.js", "", (RootedDirectoryPath)"/", CaseSensitivity.CaseSensitive);
        string url = gen.Base64DataURL();
        const string prefix = "data:application/json;base64,";
        Assert.StartsWith(prefix, url);
        string json = Encoding.UTF8.GetString(Convert.FromBase64String(url[prefix.Length..]));
        Assert.Equal(gen.String(), json);
    }

    [Fact]
    public void Json_UnmarshalRoundTrip()
    {
        Generator gen = NewGen();
        gen.AddSource(F("/skipped.ts"));
        int sourceIndex = gen.AddSource(F("/main.ts"));
        NilError(gen.SetSourceContent(sourceIndex, "foo\n\"bar\""));
        NilError(gen.AddSourceMapping(0, 1, sourceIndex, 2, 3));
        string json = gen.String();
        Assert.True(SourceMapJson.TryUnmarshal(json, out RawSourceMap? parsed));
        Assert.Equal(json, SourceMapJson.Marshal(parsed));
    }

    [Theory]
    [InlineData("""{"version":3,"version":3}""")] // duplicate names are rejected
    [InlineData("""{"version":3.0}""")] // ints must be integer literals
    [InlineData("""{"version":"3"}""")]
    [InlineData("""{"file":1}""")]
    [InlineData("""{"sources":[1]}""")]
    [InlineData("""{"x":{"a":1,"a":2}}""")]
    [InlineData("""{"x":01}""")]
    [InlineData("""{"file":"\ud800"}""")] // lone surrogate escapes are invalid UTF-8 for Go
    [InlineData("""{"file":"a"} x""")]
    [InlineData("""{"file":"a",}""")]
    [InlineData("")]
    public void Json_UnmarshalRejectsWhatGoRejects(string json)
    {
        Assert.False(SourceMapJson.TryUnmarshal(json, out _));
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData(""" { "version" : null , "x" : [ {"a":[1,-2.5e+3,true,false,null,"\u00e9\ud83d\ude00\/"]} ] } """)]
    [InlineData("""{"names":[null,"a"],"sourceRoot":null,"Version":"ignored: names match case-sensitively"}""")]
    public void Json_UnmarshalAcceptsWhatGoAccepts(string json)
    {
        Assert.True(SourceMapJson.TryUnmarshal(json, out _));
    }
}
