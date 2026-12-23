// Ported from TypeScript v7.1.2: tsc/cmd/tsc/api.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.IO;
using TsSharp.Api;
using TsSharp.Bundled;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.TsPath;
using TsSharp.Vfs.OsVfs;

namespace TsSharp.Cli;

internal static class ApiCommand
{
    internal struct ApiFlags()
    {
        public string Cwd = Directory.GetCurrentDirectory();
        public string PipePath = "";
        public string Callbacks = "";
        public bool CaseSensitive = OsVfsUtil.FS().CaseSensitivity().IsCaseSensitive();
        public bool Async;
        public bool Timing;
        public bool RunExternalCode;
    }

    private static string Usage(in ApiFlags defaults) =>
        $"""
        Usage of api:
          -async
            	use JSON-RPC protocol instead of MessagePack (for async API)
          -callbacks string
            	comma-separated list of FS callbacks and defaults to enable
          -cwd string
            	current working directory (default "{defaults.Cwd}")
          -pipe string
            	use a named pipe (Windows) or create a private Unix socket at <path>/socket, where <path> must not exist
          -runExternalCode
            	allow projects to execute configured external plugins
          -timing
            	collect per-request server processing time, folded into the client's timing snapshot
          -useCaseSensitiveFileNames
            	treat filesystem paths as case-sensitive{(defaults.CaseSensitive ? " (default true)" : "")}

        """;

    internal static int Run(Context ctx, ReadOnlySpan<string> args)
    {
        string cwd = Directory.GetCurrentDirectory();
        (ApiFlags flags, string? flagErr) = ParseFlags(args);
        if (flagErr is not null)
        {
            Console.Error.Write((flagErr == "" ? "" : flagErr + "\n") + Usage(new ApiFlags()));
            return 2;
        }

        bool isPipe = flags.PipePath != "";
        StreamReadWriteCloser? stdio = isPipe ? null : new StreamReadWriteCloser(Console.OpenStandardInput(), Console.OpenStandardOutput());
        var server = new StdioServer(new StdioServerOptions
        {
            Cwd = TsPathUtil.ToRootedDirectoryPath(flags.Cwd, TsPathUtil.RootedDirectoryPathFromAbsolute(cwd)),
            DefaultLibraryPath = BundledUtil.LibDirectoryPath(),
            Callbacks = flags.Callbacks == "" ? [] : flags.Callbacks.Split(','),
            UseCaseSensitiveFileNames = flags.CaseSensitive,
            Async = flags.Async,
            CollectTiming = flags.Timing,
            RunExternalCode = flags.RunExternalCode,
            ContentMapperSpawner = new SpawnerFunc(OsSys.spawnProcess),
            PipePath = flags.PipePath,
            In = stdio,
            Out = stdio,
        });
        if (server.Run(ctx) is not { } err) return 0;
        Console.Error.Write(err.Message + "\n");
        return 1;
    }

    internal static (ApiFlags flags, string? err) ParseFlags(ReadOnlySpan<string> args)
    {
        var flags = new ApiFlags();
        string? err = Flags.Parse(
            args,
            static name => name switch
            {
                "useCaseSensitiveFileNames" or "async" or "timing" or "runExternalCode" => true,
                "cwd" or "pipe" or "callbacks" => false,
                _ => null,
            },
            (name, value) =>
            {
                switch (name)
                {
                    case "cwd":
                        flags.Cwd = value;
                        break;
                    case "pipe":
                        flags.PipePath = value;
                        break;
                    case "callbacks":
                        flags.Callbacks = value;
                        break;
                    case "useCaseSensitiveFileNames":
                        flags.CaseSensitive = value == "true";
                        break;
                    case "async":
                        flags.Async = value == "true";
                        break;
                    case "timing":
                        flags.Timing = value == "true";
                        break;
                    case "runExternalCode":
                        flags.RunExternalCode = value == "true";
                        break;
                }
                return true;
            });
        return (flags, err);
    }
}
