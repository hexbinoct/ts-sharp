// Hashes of the binary syntax trees of the API, for comparison with Go (tools/apioracle, scripts/encoder_diff.py).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using TsSharp.Api.Encoder;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Parsing;
using TsSharp.TsPath;
using TsSharp.Vfs.OsVfs;

namespace TsSharp.Baselines.Dump;

internal static class EncodeCommand
{
    public static int Execute(ReadOnlySpan<string> args)
    {
        if (args.Length == 2 && args[0] is "-dump" or "-redump")
        {
            (_, byte[] data, byte[] again) = Encode(args[1]);
            Console.OpenStandardOutput().Write(args[0] == "-dump" ? data : again);
            return 0;
        }
        var files = new List<string>();
        while (Console.ReadLine() is { } file)
        {
            files.Add(file);
        }
        string[] results = new string[files.Count];
        int next = -1;
        Thread[] threads = Enumerable.Range(0, Environment.ProcessorCount).Select(_ => new Thread(() =>
        {
            for (int i; (i = Interlocked.Increment(ref next)) < files.Count;)
            {
                try
                {
                    results[i] = Encode(files[i]).line;
                }
                catch (Exception e)
                {
                    results[i] = files[i] + " panic";
                    Console.Error.WriteLine(files[i] + ": " + e);
                }
            }
        }, 256 << 20)).ToArray();
        foreach (Thread thread in threads)
        {
            thread.Start();
        }
        foreach (Thread thread in threads)
        {
            thread.Join();
        }
        Console.Write(string.Join('\n', results) + "\n");
        return 0;
    }

    private static (string line, byte[] data, byte[] again) Encode(string file)
    {
        RootedFilePath fileName = TsPathUtil.RootedFilePathFromNormalized(file);
        (string text, bool ok) = OsVfsUtil.FS().ReadFile(fileName);
        if (!ok)
        {
            return (file + " unreadable", null, null);
        }
        var options = new SourceFileParseOptions
        {
            FileName = fileName,
            PathKey = CaseSensitivityExtensions.PathKey(CaseSensitivity.CaseSensitive, fileName.AsPath()),
            ExternalModuleIndicatorOptions = new ExternalModuleIndicatorOptions { JSX = file.Length % 2 == 0, Force = file.Length % 3 == 0 }, // some of each
        };
        SourceFile sourceFile = ParserUtil.ParseSourceFile(options, text, CoreUtil.GetScriptKindFromFileName(fileName));
        Uint128 hash = Xxh3.HashString128(text);
        sourceFile.Hash = new UInt128(hash.Hi, hash.Lo);
        (byte[] data, int nodes) = Bytes(EncoderUtil.EncodeSourceFile(sourceFile));
        using var statements = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (Node statement in sourceFile.Statements.Nodes)
        {
            statements.AppendData(Bytes(EncoderUtil.EncodeNode(statement, sourceFile)).data);
        }
        string line = $"{file} {nodes} {Hash(data)} {Convert.ToHexStringLower(statements.GetHashAndReset())} ";
        (SourceFile decoded, Exception err) = DecoderUtil.DecodeSourceFile(data);
        if (err != null)
        {
            return (line + err.Message, data, null);
        }
        byte[] again = Bytes(EncoderUtil.EncodeSourceFile(decoded)).data;
        return (line + Hash(again), data, again);
    }

    private static (byte[] data, int nodes) Bytes(EncodedTree tree)
    {
        using (tree)
        {
            return (tree.ToArray(), tree.Table.Nodes.Length);
        }
    }

    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
}
