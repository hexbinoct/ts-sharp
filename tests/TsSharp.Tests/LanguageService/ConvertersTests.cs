// Ported from TypeScript v7.1.2: tsc/internal/ls/lsconv/converters_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Lsp.LsProto;
using TsSharp.Parsing;
using TsSharp.SpanMapping;
using TsSharp.TsPath;
using Xunit;
using Range = TsSharp.Lsp.LsProto.Range;
using SpanKind = TsSharp.SpanMapping.Kind;

namespace TsSharp.Tests.LanguageServices;

public sealed class ConvertersTests
{
    [Theory]
    [InlineData("file:///path/to/file.ts", "/path/to/file.ts")]
    [InlineData("file://server/share/file.ts", "//server/share/file.ts")]
    [InlineData("file:///d%3A/work/ts932/lib/utils.ts", "d:/work/ts932/lib/utils.ts")]
    [InlineData("file:///D%3A/work/ts932/lib/utils.ts", "D:/work/ts932/lib/utils.ts")]
    [InlineData("file:///d%3A/work/ts932/app/%28test%29/comp/comp-test.tsx", "d:/work/ts932/app/(test)/comp/comp-test.tsx")]
    [InlineData("file:///path/to/file.ts#section", "/path/to/file.ts")]
    [InlineData("file:///c:/test/me", "c:/test/me")]
    [InlineData("file://shares/files/c%23/p.cs", "//shares/files/c#/p.cs")]
    [InlineData("file:///c:/Source/Z%C3%BCrich%20or%20Zurich%20(%CB%88zj%CA%8A%C9%99r%C9%AAk,/Code/resources/app/plugins/c%23/plugin.json", "c:/Source/Zürich or Zurich (ˈzjʊərɪk,/Code/resources/app/plugins/c#/plugin.json")]
    [InlineData("file:///c:/test %25/path", "c:/test %/path")]
    // {"file:?q", "/"},
    [InlineData("file:///_:/path", "/_:/path")]
    [InlineData("file:///users/me/c%23-projects/", "/users/me/c#-projects")]
    [InlineData("file:///a/../b.ts", "/b.ts")]
    [InlineData("file://localhost/c%24/GitDevelopment/express", "//localhost/c$/GitDevelopment/express")]
    [InlineData("file:///c%3A/test%20with%20%2525/c%23code", "c:/test with %25/c#code")]
    [InlineData("untitled:Untitled-1", "^/~ts-uri~/untitled/ts-nul-authority/Untitled-1")]
    [InlineData("untitled:Untitled-1#fragment", "^/~ts-uri~/untitled/ts-nul-authority/~ts-uri-escape~556e7469746c65642d310023667261676d656e74~")]
    [InlineData("untitled:c:/Users/jrieken/Code/abc.txt", "^/~ts-uri~/untitled/ts-nul-authority/~ts-uri-escape~633a~/Users/jrieken/Code/abc.txt")]
    [InlineData("untitled:C:/Users/jrieken/Code/abc.txt", "^/~ts-uri~/untitled/ts-nul-authority/~ts-uri-escape~433a~/Users/jrieken/Code/abc.txt")]
    [InlineData("untitled://wsl%2Bubuntu/home/jabaile/work/TypeScript/newfile.ts", "^/~ts-uri~/untitled/wsl%2Bubuntu/home/jabaile/work/TypeScript/newfile.ts")]
    public void DocumentURIToFileName(string uri, string fileName) => Assert.Equal(fileName, FileName(uri).AsString());

    [Theory]
    [InlineData("/path/to/file.ts", "file:///path/to/file.ts")]
    [InlineData("//server/share/file.ts", "file://server/share/file.ts")]
    [InlineData("d:/work/ts932/lib/utils.ts", "file:///d%3A/work/ts932/lib/utils.ts")]
    [InlineData("D:/work/ts932/lib/utils.ts", "file:///d%3A/work/ts932/lib/utils.ts")]
    [InlineData("d:/work/ts932/app/(test)/comp/comp-test.tsx", "file:///d%3A/work/ts932/app/%28test%29/comp/comp-test.tsx")]
    [InlineData("c:/test/me", "file:///c%3A/test/me")]
    [InlineData("//shares/files/c#/p.cs", "file://shares/files/c%23/p.cs")]
    [InlineData("c:/Source/Zürich or Zurich (ˈzjʊərɪk,/Code/resources/app/plugins/c#/plugin.json", "file:///c%3A/Source/Z%C3%BCrich%20or%20Zurich%20%28%CB%88zj%CA%8A%C9%99r%C9%AAk%2C/Code/resources/app/plugins/c%23/plugin.json")]
    [InlineData("c:/test %/path", "file:///c%3A/test%20%25/path")]
    [InlineData("/", "file:///")]
    [InlineData("/_:/path", "file:///_%3A/path")]
    [InlineData("//localhost/c$/GitDevelopment/express", "file://localhost/c%24/GitDevelopment/express")]
    [InlineData("c:/test with %25/c#code", "file:///c%3A/test%20with%20%2525/c%23code")]
    [InlineData("^/untitled/ts-nul-authority/Untitled-1", "untitled:Untitled-1")]
    [InlineData("^/untitled/ts-nul-authority/c:/Users/jrieken/Code/abc.txt", "untitled:c:/Users/jrieken/Code/abc.txt")]
    [InlineData("^/untitled/wsl%2Bubuntu/home/jabaile/work/TypeScript/newfile.ts", "untitled://wsl%2Bubuntu/home/jabaile/work/TypeScript/newfile.ts")]
    // Not in the Go test: every character that Go escapes, and those it leaves alone.
    [InlineData("/!\"#$%&'()*+,-.;<=>?@[\\]^_`{|}~/a1", "file:///%21%22%23%24%25%26%27%28%29%2A%2B%2C-.%3B%3C%3D%3E%3F%40%5B%5C%5D%5E_%60%7B%7C%7D~/a1")]
    [InlineData("/\U0001F600.ts", "file:///%F0%9F%98%80.ts")]
    public void FileNameToDocumentURI(string fileName, string uri) =>
        Assert.Equal(uri, LsConvUtil.FileNameToDocumentURI((RootedFilePath)fileName).ToString());

    [Fact]
    public void FileNameToDocumentURI_TrailingSeparator() =>
        Assert.Equal("file:///users/me/c%23-projects", LsConvUtil.FileNameToDocumentURI(TsPathUtil.RootedFilePathFromAbsolute("/users/me/c#-projects/")).ToString());

    private static RootedFilePath FileName(string uri) => new DocumentUri(uri).FileName();

    [Fact]
    public void NonFileDocumentURIRoundTripsThroughNormalizedFileName()
    {
        Assert.Equal(
            TsPathUtil.RootedFilePathFromNormalized("^/~ts-uri~/custom/ts-nul-authority/folder/~ts-uri-escape~2e2e~/~ts-uri~/~ts-uri-escape~636166c3a95c66696c65~.ts"),
            FileName("custom:folder/../~ts-uri~/café\\file.ts"));
        Assert.Equal((RootedFilePath)"^/~ts-uri~/custom/ts-nul-authority/.git/file.ts", FileName("custom:.git/file.ts"));
        Assert.Equal(
            TsPathUtil.RootedFilePathFromNormalized("^/~ts-uri~/custom/ts-nul-authority/~ts-uri-escape~7e74732d7572692d6573636170657e6469722e6a73~/~ts-uri-escape~66696c65003f783d31~.ts"),
            FileName("custom:~ts-uri-escape~dir.js/file.ts?x=1"));
        Assert.Equal(FileName("custom:c:/dir/other.ts").Directory(), FileName("custom:c:/dir/file.ts?x=1").Directory());

        foreach (string uri in (string[])["custom:path\\file.ts", "custom:~ts-uri~file.ts", "custom:~ts-uri-escape~file.ts"])
        {
            Assert.Equal(TsPathUtil.ExtensionTs, FileName(uri).Extension());
        }
        foreach (string uri in (string[])["custom:~ts-uri-escape~types.d.ts", "custom:~ts-uri-escape~types.d.mts", "custom:~ts-uri-escape~types.d.css.ts"])
        {
            Assert.True(FileName(uri).IsDeclarationFile());
        }
        Assert.Equal(TsPathUtil.ExtensionDts, FileName("custom:~ts-uri-escape~types.d.ts").Extension());
        Assert.Equal(TsPathUtil.ExtensionDmts, FileName("custom:~ts-uri-escape~types.d.mts").Extension());
        Assert.EndsWith(".d.css.ts", FileName("custom:~ts-uri-escape~types.d.css.ts").AsString());

        Assert.Equal(FileName("custom:folder/dep.ts").Directory(), FileName("custom:folder/main\\file.ts").Directory());

        Assert.Equal(FileName("custom://a/b/dep.ts"), FileName("custom://a/main.ts").Directory().ResolveFile("../b/dep.ts"));
        Assert.Equal(FileName("custom://a/dep.ts"), FileName("custom://a").Directory().ResolveFile("dep.ts"));
        RootedFilePath queryFile = FileName("custom:path/file.ts?rev=a/b");
        Assert.Equal(TsPathUtil.ExtensionTs, queryFile.Extension());
        Assert.Equal(FileName("custom:path/other.ts").Directory(), queryFile.Directory());
        Assert.NotEqual(
            new DocumentUri("custom:~ts-uri-escape~Foo.ts").PathKey(CaseSensitivity.CaseInsensitive),
            new DocumentUri("custom:~ts-uri-escape~foo.ts").PathKey(CaseSensitivity.CaseInsensitive));

        Assert.Equal(
            "custom:~ts-uri-escape~666f6f~.ts",
            LsConvUtil.FileNameToDocumentURI(TsPathUtil.RootedFilePathFromNormalized("^/custom/ts-nul-authority/~ts-uri-escape~666f6f~.ts")).ToString());
        Assert.Equal(
            "custom:~ts-uri-escape~ff~",
            LsConvUtil.FileNameToDocumentURI(TsPathUtil.RootedFilePathFromNormalized("^/~ts-uri~/custom/ts-nul-authority/~ts-uri-escape~ff~")).ToString());

        Assert.NotEqual(FileName("custom:name.ts\\"), FileName("custom:name..ts"));
    }

    [Theory]
    [InlineData("untitled:folder/../file.ts")]
    [InlineData("vscode-vfs://github/path//file.ts")]
    [InlineData("custom:/path/./file.ts/")]
    [InlineData("custom:")]
    [InlineData("custom:///path")]
    [InlineData("custom://authority")]
    [InlineData("custom://authority/")]
    [InlineData("custom:path/file.ts?rev=a/b#frag/c")]
    [InlineData("custom://authority/path/file.ts#frag/a")]
    [InlineData("custom:path\\file.ts")]
    [InlineData("custom:.git/file.ts")]
    [InlineData("custom:..hidden/file.ts")]
    [InlineData("custom://~ts-uri~/path")]
    [InlineData("custom://ts-nul-authority/path")]
    [InlineData("custom:~ts-uri-escape~file.ts")]
    [InlineData("custom:~ts-uri-escape~no-path")]
    [InlineData("custom://authority/~ts-uri-no-path~~")]
    [InlineData("custom:~ts-uri-spec~666f6f~/file.ts?x=1")]
    [InlineData("custom:folder/../~ts-uri~/café\\file.ts")]
    [InlineData("custom:name.ts\\")]
    [InlineData("custom:name..ts")]
    public void NonFileDocumentURIRoundTrip(string uri)
    {
        RootedFilePath fileName = FileName(uri);
        Assert.Equal(fileName, TsPathUtil.RootedFilePathFromNormalized(fileName.AsString()));
        Assert.Equal(uri, LsConvUtil.FileNameToDocumentURI(fileName).ToString());
    }

    private sealed class TestScript(string name, string text) : Script
    {
        public RootedFilePath FileName() => TsPathUtil.ToRootedFilePath(name, (RootedDirectoryPath)"/");
        public RootedFilePath OriginalFileName() => FileName();
        public string Text() => text;
        public string OriginalText() => text;
        public SpanMap? SpanMap() => null;
    }

    private static (Converters converters, Script script) NewTestConverters(string text, bool utf8 = false)
    {
        LSPLineMap lineMap = LsConvUtil.ComputeLSPLineStarts(text);
        return (new Converters(utf8 ? PositionEncodingKind.UTF8 : PositionEncodingKind.UTF16, _ => lineMap), new TestScript("test.ts", text));
    }

    private static int ToOffset(Converters converters, Script script, uint line, uint character) =>
        Assert.Single(converters.FromLSPPosition(script, new Position(line, character), Feature.All)).Position;

    private static SourceFile Parse(string text, string fileName, string pathKey) =>
        ParserUtil.ParseSourceFile(new SourceFileParseOptions { FileName = (RootedFilePath)fileName, PathKey = (PathKey)pathKey }, text, ScriptKind.TS);

    [Fact]
    public void SourceFileProjectionExpansion()
    {
        const string original = "x";
        SourceFile canonical = Parse(" x", "/component.vue", "/component.vue");
        SourceFile supplemental = Parse("  x", "/component.vue", "/component.vue::supplemental");
        canonical.SetContentMapperInfo(new ContentMapperSourceFileInfo
        {
            OriginalText = original,
            ContentMapper = "mapper",
            SpanMap = SpanMapUtil.New([new Segment { VirtualStart = 1, VirtualEnd = 2, OriginalEnd = 1, Kind = SpanKind.Verbatim, Features = Feature.All }]),
            SupplementalSourceFiles = [supplemental],
        });
        supplemental.SetContentMapperInfo(new ContentMapperSourceFileInfo
        {
            OriginalText = original,
            ContentMapper = "mapper",
            SpanMap = SpanMapUtil.New([new Segment { VirtualStart = 2, VirtualEnd = 3, OriginalEnd = 1, Kind = SpanKind.Verbatim, Features = Feature.All }]),
            CanonicalSourceFile = canonical,
        });
        LSPLineMap lineMap = LsConvUtil.ComputeLSPLineStarts(original);
        var converters = new Converters(PositionEncodingKind.UTF16, _ => lineMap);

        MappedPosition<SourceFile>[] positions = converters.FromLSPPositionForSourceFile(canonical, default, Feature.Hover);
        Assert.Equal(2, positions.Length);
        Assert.Same(canonical, positions[0].Script);
        Assert.Equal(1, positions[0].Position);
        Assert.Same(supplemental, positions[1].Script);
        Assert.Equal(2, positions[1].Position);

        // Not in the Go test: the same for ranges, and back.
        MappedSpan<SourceFile>[] spans = converters.FromLSPRangeForSourceFile(canonical, new Range(new Position(0, 0), new Position(0, 1)), Feature.Hover);
        Assert.Equal([new(canonical, new TextRange(1, 2), Fidelity.Exact), new(supplemental, new TextRange(2, 3), Fidelity.Exact)], spans);
        Assert.Equal((new Range(new Position(0, 0), new Position(0, 1)), Fidelity.Exact), converters.ToLSPRange(supplemental, new TextRange(2, 3)));
    }

    // A failed mapper leaves an empty virtual file without a span map, while the line map still
    // describes the non-ASCII original text. Its second line starts at byte 3, so converting
    // hover positions and inlay-hint ranges previously tried to scan the empty file from
    // offset 3 and panicked. Both requests must instead clamp to the virtual file's offset 0.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedContentMapperPosition(bool utf8)
    {
        const string original = "é\nhover here\n";
        SourceFile file = Parse("", "/component.box", "/component.box");
        file.SetContentMapperInfo(new ContentMapperSourceFileInfo { OriginalText = original, ContentMapper = "mapper" });
        Assert.True(file.IsContentMapperFailureStub());

        LSPLineMap lineMap = LsConvUtil.ComputeLSPLineStarts(original);
        var converters = new Converters(utf8 ? PositionEncodingKind.UTF8 : PositionEncodingKind.UTF16, _ => lineMap);
        MappedPosition<SourceFile>[] positions = converters.FromLSPPositionForSourceFile(file, new Position(1, 2), Feature.Hover);
        Assert.Equal(0, Assert.Single(positions).Position);

        MappedSpan<SourceFile>[] ranges = converters.FromLSPRangeIntersectingForSourceFile(file, new Range(new Position(1, 0), new Position(1, 5)), Feature.InlayHints);
        Assert.Equal(new TextRange(0, 0), Assert.Single(ranges).Span);
    }

    // UTF16: Go's TestConvertersInvalidUTF8 has an invalid byte here; the counterpart in our text is a lone surrogate.
    [Fact]
    public void LoneSurrogate()
    {
        const string text = "a\uD83Db\ncd";
        (Converters conv, Script script) = NewTestConverters(text);
        foreach ((uint line, uint character, int offset) in ((uint, uint, int)[])[(0, 0, 0), (0, 1, 1), (0, 2, 2), (0, 3, 3), (1, 0, 4), (1, 1, 5), (1, 2, 6)])
        {
            Assert.Equal(offset, ToOffset(conv, script, line, character));
            Assert.Equal(new Position(line, character), conv.ToLSPPosition(script, offset).position);
        }

        // A UTF-8 client got it as U+FFFD, which takes three bytes.
        (conv, script) = NewTestConverters(text, utf8: true);
        foreach ((uint character, int offset) in ((uint, int)[])[(0, 0), (1, 1), (4, 2), (5, 3)])
        {
            Assert.Equal(offset, ToOffset(conv, script, 0, character));
            Assert.Equal(new Position(0, character), conv.ToLSPPosition(script, offset).position);
        }
    }

    public static TheoryData<string> ReferenceTexts =>
    [
        "",
        "hello\nworld",
        "hello\r\nworld\r\n!",
        "a\rb\rc",
        "abc\n",
        "ab\u2014cd\nef",
        "α\nβ\nγδε\nzz",
        "x\U0001F600y\nz",
        "ab\U0001F600\ncd\U0001F60A",
        "\U0001F600\U0001F601\U0001F602",
        "α — \U0001F600\r\nβ\nγ\r",
        "  \tαβ\n\t\U0001F600  end\n",
        "\U0001F468\u200D\U0001F4BB\nnext",
        "\n\n\r\n\r",
        // Not in the Go test. Only the compiler breaks lines at U+2028, U+2029 and U+0085.
        "a\u2028b\u2029c\u0085d\ne",
        "\r\r\n\n\r",
        "é\r\nß\r",
        "\uD83D\n\uDE00",
        "\uDE00\uD83D",
    ];

    /// <summary>
    /// Go compares with Node.js here. Our offsets are what Node computes, so the reference is Go's own algorithm instead,
    /// on UTF-8 bytes, for every offset and for every position up to some characters after the end of each line.
    /// </summary>
    [Theory]
    [MemberData(nameof(ReferenceTexts))]
    public void AgainstReference(string text)
    {
        CompareWithReference(text, utf8: false);
        CompareWithReference(text, utf8: true);
    }

    [Fact]
    public void AgainstReference_Random()
    {
        string[] pieces = ["a", "bc", "\n", "\r", "\r\n", "é", "\u2028", "—", "\U0001F600", "\uD83D", "\uDE00", "\t"];
        var random = new Random(42);
        for (int i = 0; i < 2000; i++)
        {
            var text = new StringBuilder();
            for (int n = random.Next(12); n > 0; n--)
            {
                text.Append(pieces[random.Next(pieces.Length)]);
            }
            CompareWithReference(text.ToString(), utf8: false);
            CompareWithReference(text.ToString(), utf8: true);
        }
    }

    private static void CompareWithReference(string text, bool utf8)
    {
        (Converters conv, Script script) = NewTestConverters(text, utf8);
        var reference = new Reference(text, utf8);
        for (int offset = 0; offset <= text.Length; offset++)
        {
            if (offset > 0 && offset < text.Length && char.IsSurrogatePair(text[offset - 1], text[offset]))
            {
                continue; // no counterpart in Go
            }
            Position position = conv.ToLSPPosition(script, offset).position;
            Assert.Equal(reference.ToPosition(offset), position);
            Assert.Equal(offset, ToOffset(conv, script, position.Line, position.Character));
        }
        uint[] characters = [.. Enumerable(12), 1000, int.MaxValue, (uint)int.MaxValue + 1, uint.MaxValue];
        for (uint line = 0; line < reference.LineCount + 2; line++)
        {
            foreach (uint character in characters)
            {
                Assert.Equal(reference.ToOffset(line, character), ToOffset(conv, script, line, character));
            }
        }
    }

    private static IEnumerable<uint> Enumerable(uint count)
    {
        for (uint i = 0; i < count; i++)
        {
            yield return i;
        }
    }

    /// <summary>Go's algorithm on bytes, with offsets translated at the edges.</summary>
    private sealed class Reference
    {
        private readonly bool _utf8;
        private readonly byte[] _bytes;
        private readonly int[] _byteOffset;
        private readonly int[] _utf16Offset;
        private readonly List<int> _lineStarts = [0];
        private readonly bool _ascii = true;

        public int LineCount => _lineStarts.Count;

        public Reference(string text, bool utf8)
        {
            _utf8 = utf8;
            _bytes = Encoding.UTF8.GetBytes(text);
            _byteOffset = new int[text.Length + 1];
            _utf16Offset = new int[_bytes.Length + 1];
            int b = 0;
            for (int i = 0; i < text.Length;)
            {
                int size = i + 1 < text.Length && char.IsSurrogatePair(text[i], text[i + 1]) ? 2 : 1;
                int byteSize = Encoding.UTF8.GetByteCount(text.AsSpan(i, size));
                _utf16Offset.AsSpan(b, byteSize).Fill(i); // the middle of a character counts as its start
                _byteOffset[i] = b;
                b += byteSize;
                i += size;
            }
            _byteOffset[text.Length] = b;
            _utf16Offset[b] = text.Length;
            for (int i = 0; i < _bytes.Length; i++)
            {
                _ascii &= _bytes[i] < 0x80;
                if (_bytes[i] == '\r' && i + 1 < _bytes.Length && _bytes[i + 1] == '\n')
                {
                    i++;
                }
                if (_bytes[i] is (byte)'\r' or (byte)'\n')
                {
                    _lineStarts.Add(i + 1);
                }
            }
        }

        private static int Utf16Length(ReadOnlySpan<byte> s, out int size)
        {
            Rune.DecodeFromUtf8(s, out Rune rune, out size);
            return rune.Utf16SequenceLength;
        }

        public Position ToPosition(int offset)
        {
            int position = _byteOffset[offset];
            int line = _lineStarts.FindLastIndex(start => start <= position);
            int character = position - _lineStarts[line];
            if (!_ascii && !_utf8)
            {
                character = 0;
                for (int i = _lineStarts[line]; i < position;)
                {
                    character += Utf16Length(_bytes.AsSpan(i), out int size);
                    i += size;
                }
            }
            return new Position((uint)line, (uint)character);
        }

        public int ToOffset(uint line, uint uCharacter)
        {
            int character = (int)uCharacter;
            if (line >= _lineStarts.Count)
            {
                return _utf16Offset[_bytes.Length];
            }
            int start = _lineStarts[(int)line];
            int lineEnd = line + 1 < _lineStarts.Count ? _lineStarts[(int)line + 1] : _bytes.Length;
            if (_ascii || _utf8)
            {
                return _utf16Offset[Math.Max(start, Math.Min(unchecked(start + character), lineEnd))];
            }
            int pos = start;
            int utf16Char = 0;
            while (pos < lineEnd)
            {
                int length = Utf16Length(_bytes.AsSpan(pos), out int size);
                if (utf16Char + length > character)
                {
                    break;
                }
                utf16Char += length;
                pos += size;
            }
            return _utf16Offset[pos];
        }
    }

    // ---- not in the Go tests -------------------------------------------------------------------------------------

    [Theory]
    [InlineData("", new[] { 0 }, true)]
    [InlineData("a", new[] { 0 }, true)]
    [InlineData("a\nb\rc\r\nd\n", new[] { 0, 2, 4, 7, 9 }, true)]
    [InlineData("\r\r\n\n\r", new[] { 0, 1, 3, 4, 5 }, true)]
    [InlineData("a\u2028b\u2029c\u0085d\ve\ff\ng", new[] { 0, 12 }, false)]
    [InlineData("\u007F", new[] { 0 }, true)]
    [InlineData("\u0080", new[] { 0 }, false)]
    public void LineStarts(string text, int[] lineStarts, bool asciiOnly)
    {
        LSPLineMap map = LsConvUtil.ComputeLSPLineStarts(text);
        Assert.Equal(lineStarts, map.LineStarts);
        Assert.Equal(asciiOnly, map.AsciiOnly);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(6, 2)]
    [InlineData(7, 3)]
    [InlineData(100, 4)]
    public void ComputeIndexOfLineStart(int position, int line) =>
        Assert.Equal(line, LsConvUtil.ComputeLSPLineStarts("a\nb\rc\r\nd\n").ComputeIndexOfLineStart(position));

    /// <summary>U+2028 is a line break for the compiler only, so the two kinds of line must not be confused.</summary>
    [Fact]
    public void CompilerLinesAreNotProtocolLines()
    {
        const string text = "let a\u2028let b\nlet c";
        SourceFile file = Parse(text, "/a.ts", "/a.ts");
        Assert.Equal([0, 6, 12], file.ECMALineMap());

        LSPLineMap lineMap = LsConvUtil.ComputeLSPLineStarts(text);
        var utf16 = new Converters(PositionEncodingKind.UTF16, _ => lineMap);
        var utf8 = new Converters(PositionEncodingKind.UTF8, _ => lineMap);
        Assert.Equal(new Position(0, 10), utf16.ToLSPPosition(file, 10).position);
        Assert.Equal(new Position(0, 12), utf8.ToLSPPosition(file, 10).position);
        Assert.Equal(new Position(1, 4), utf16.ToLSPPosition(file, 16).position);
        Assert.Equal(new Position(1, 4), utf8.ToLSPPosition(file, 16).position);
    }

    /// <summary>A position in the middle of a character means the start of the character.</summary>
    [Fact]
    public void MiddleOfCharacter()
    {
        (Converters conv, Script script) = NewTestConverters("x\U0001F600y");
        Assert.Equal([0, 1, 1, 3, 4, 4], Offsets(conv, script, 6));
        Assert.Equal(new Position(0, 2), conv.ToLSPPosition(script, 2).position);

        (conv, script) = NewTestConverters("x\U0001F600é", utf8: true);
        Assert.Equal([0, 1, 1, 1, 1, 3, 3, 4, 4], Offsets(conv, script, 9));
    }

    private static int[] Offsets(Converters conv, Script script, uint count)
    {
        var offsets = new int[count];
        for (uint i = 0; i < count; i++)
        {
            offsets[i] = ToOffset(conv, script, 0, i);
        }
        return offsets;
    }

    /// <summary>
    /// A character past the end of the line means the start of the next line (after the line break), not the line's end; a
    /// line past the last one means the end of the text. Offsets outside the text are clamped.
    /// </summary>
    [Theory]
    [InlineData("ab\r\ncd")]
    [InlineData("éb\r\ncd")]
    public void PastTheEnd(string text)
    {
        foreach (bool utf8 in (bool[])[false, true])
        {
            (Converters conv, Script script) = NewTestConverters(text, utf8);
            Assert.Equal(4, ToOffset(conv, script, 0, 100));
            Assert.Equal(6, ToOffset(conv, script, 1, 100));
            Assert.Equal(6, ToOffset(conv, script, 2, 0));
            Assert.Equal(6, ToOffset(conv, script, 1000, 1000));
            Assert.Equal(new Position(1, 2), conv.ToLSPPosition(script, 100).position);
            Assert.Equal(new Position(0, 0), conv.ToLSPPosition(script, -1).position);
        }
    }

    [Fact]
    public void Diagnostics()
    {
        const string text = "/** @deprecated */ let \U0001F600x;";
        SourceFile file = Parse(text, "/a b.ts", "/a b.ts");
        LSPLineMap lineMap = LsConvUtil.ComputeLSPLineStarts(text);
        var converters = new Converters(PositionEncodingKind.UTF8, _ => lineMap);
        var diagnostic = AstUtil.NewDiagnostic(file, new TextRange(25, 26), DiagnosticMessages.Diagnostics.X_0_is_declared_but_its_value_is_never_read, "x");
        diagnostic.AddRelatedInfo(AstUtil.NewDiagnostic(file, new TextRange(0, 3), DiagnosticMessages.Diagnostics.X_0_was_also_declared_here, "x"));

        // Without capabilities: the bare diagnostic.
        global::TsSharp.Lsp.LsProto.Diagnostic result = LsConvUtil.DiagnosticToLSPPull(Context.Background, converters, diagnostic, reportStyleChecksAsWarnings: false);
        Assert.Equal(new Range(new Position(0, 27), new Position(0, 28)), result.Range);
        Assert.Equal(DiagnosticSeverity.Error, result.Severity);
        Assert.Equal(6133, result.Code?.Integer);
        Assert.Equal("ts", result.Source);
        Assert.Equal("'x' is declared but its value is never read.", result.Message.String);
        Assert.Null(result.Tags);
        Assert.Null(result.RelatedInformation);
        Assert.Equal(DiagnosticSeverity.Warning, LsConvUtil.DiagnosticToLSPPull(Context.Background, converters, diagnostic, reportStyleChecksAsWarnings: true).Severity);

        Context ctx = LsProtoUtil.WithClientCapabilities(Context.Background, new ResolvedClientCapabilities(new ClientCapabilities
        {
            TextDocument = new TextDocumentClientCapabilities
            {
                PublishDiagnostics = new PublishDiagnosticsClientCapabilities
                {
                    RelatedInformation = true,
                    TagSupport = new ClientDiagnosticsTagOptions { ValueSet = [DiagnosticTag.Unnecessary, DiagnosticTag.Deprecated] },
                },
            },
        }));
        result = LsConvUtil.DiagnosticToLSPPush(ctx, converters, diagnostic);
        Assert.Equal([DiagnosticTag.Unnecessary], result.Tags);
        DiagnosticRelatedInformation related = Assert.Single(result.RelatedInformation!);
        Assert.Equal("file:///a%20b.ts", related.Location.Uri.ToString());
        Assert.Equal(new Range(new Position(0, 0), new Position(0, 3)), related.Location.Range);
        Assert.Equal("'x' was also declared here.", related.Message);
    }
}
