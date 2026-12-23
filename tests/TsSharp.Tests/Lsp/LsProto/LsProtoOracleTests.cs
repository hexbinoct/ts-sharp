// Compares the LSP codec with the answers of TypeScript v7.1.2's own (tsc/internal/lsp/lsproto) for a part of the
// samples of scripts/lsp_codec_diff.py, which also writes the file (--golden) and makes the full comparison.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using TsSharp.LspCodec;
using Xunit;

namespace TsSharp.Tests.Lsp.LsProto;

public sealed class LsProtoOracleTests
{
    private static string OracleFile([CallerFilePath] string thisFile = "") =>
        Path.Combine(Path.GetDirectoryName(thisFile)!, "Oracle", "lsproto-oracle.json.gz");

    [Fact]
    public void EveryTypeDecodesAndEncodesAsInGo()
    {
        using var stream = new GZipStream(File.OpenRead(OracleFile()), CompressionMode.Decompress);
        using JsonDocument cases = JsonDocument.Parse(stream);
        var different = new List<string>();
        var types = new HashSet<string>();
        foreach (JsonElement c in cases.RootElement.EnumerateArray())
        {
            string type = c[0].GetString()!;
            string json = c[1].GetString()!; // one char per byte
            types.Add(type);
            (string result, bool ok) = Codec.Run(type, Encoding.Latin1.GetBytes(json));
            if (ok != c[2].GetBoolean() || result != c[3].GetString())
            {
                different.Add($"{type} {json}\n  Go {c[3]}\n  C# {result}");
            }
        }
        Assert.True(different.Count == 0, $"{different.Count} different:\n{string.Join('\n', different[..System.Math.Min(20, different.Count)])}");
        Assert.True(types.Count > 600);
    }
}
