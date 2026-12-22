// Ported from TypeScript v7.1.2: tsc/internal/execute/build/buildtask_test.go, buildtask_contentmapper_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using TsSharp.Compiling;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Execute.Build;
using TsSharp.Execute.Incremental;
using TsSharp.Execute.Tsc;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using Xunit;

namespace TsSharp.Tests.Execute;

public sealed class BuildTaskTests
{
    private sealed class timestampTestSystem : ISystem
    {
        public TextWriter Writer() => TextWriter.Null;

        public TextWriter ErrorWriter() => TextWriter.Null;

        public IFS FS() => throw new NotSupportedException();

        public RootedDirectoryPath DefaultLibraryPath() => default;

        public RootedDirectoryPath GetCurrentDirectory() => default;

        public bool WriteOutputIsTTY() => false;

        public int GetWidthOfTerminal() => 0;

        public (string value, bool ok) GetEnvironmentVariable(string name) => ("", false);

        public DateTime Now() => DateTime.UnixEpoch.AddSeconds(1);

        public TimeSpan SinceStart() => default;

        public (IGoReadWriteCloser rwc, Exception err) Spawn(string[] command, string dir, IGoWriter stderr) => throw new NotSupportedException();
    }

    /// <summary>Go: <c>cancellingTimestampFS</c>.</summary>
    private sealed class chtimesFS(Action cancel) : IFS
    {
        internal readonly List<RootedPath> files = [];

        public CaseSensitivity CaseSensitivity() => global::TsSharp.TsPath.CaseSensitivity.CaseSensitive;

        public bool FileExists(RootedFilePath path) => false;

        public (string contents, bool ok) ReadFile(RootedFilePath path) => ("", false);

        public Exception WriteFile(RootedFilePath path, string data) => null;

        public Exception AppendFile(RootedFilePath path, string data) => null;

        public Exception Remove(RootedPath path) => null;

        public Exception Chtimes(RootedPath path, DateTime aTime, DateTime mTime)
        {
            files.Add(path);
            cancel();
            return null;
        }

        public bool DirectoryExists(RootedDirectoryPath path) => false;

        public Entries GetAccessibleEntries(RootedDirectoryPath path) => default;

        public IFileInfo Stat(RootedPath path) => null;

        public RootedPath Realpath(RootedPath path) => path;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestTimestampUpdatesStopOnCancellation(bool before)
    {
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        try
        {
            var fs = new chtimesFS(cancel);
            var options = new CompilerOptions
            {
                Build = Tristate.TSTrue,
                Declaration = Tristate.TSTrue,
                ConfigFilePath = TsPathUtil.RootedFilePathFromNormalized("/src/tsconfig.json"),
            };
            var task = new BuildTask
            {
                resolved = TsOptionsUtil.NewParsedCommandLine(options, [TsPathUtil.RootedFilePathFromNormalized("/src/a.ts"), TsPathUtil.RootedFilePathFromNormalized("/src/b.ts")], null, TsPathUtil.RootedDirectoryPathFromNormalized("/src"), CaseSensitivity.CaseSensitive),
                result = new taskResult(),
            };
            var orchestrator = new Orchestrator
            {
                opts = new Options
                {
                    Sys = new timestampTestSystem(),
                    Command = new ParsedBuildCommandLine { CompilerOptions = options, BuildOptions = new BuildOptions() },
                },
                host = new buildHost { innerHost = CompilerUtil.NewCompilerHost(fs, TsPathUtil.RootedDirectoryPathFromNormalized("/lib"), null, null, null) },
            };
            if (before)
            {
                cancel();
            }

            task.updateTimeStamps(ctx, orchestrator, null, Diagnostics.Updating_output_timestamps_of_project_0);

            Assert.Same(Context.Canceled, ctx.Err());
            Assert.Equal(before ? 0 : 1, fs.files.Count);
            Assert.DoesNotContain(TsPathUtil.RootedPathFromNormalized("/src/tsconfig.tsbuildinfo"), fs.files);
        }
        finally
        {
            cancel();
        }
    }

    [Fact]
    public void TestContentMapperVirtualFilePaths()
    {
        var buildInfo = new BuildInfo
        {
            Root =
            [
                new BuildInfoRoot { NonIncremental = "/src/a.vue" },
                new BuildInfoRoot { NonIncremental = "/src/b.ts" },
                new BuildInfoRoot { NonIncremental = "/src/a.vue.0" },
            ],
        };
        var roots = buildInfo.GetBuildInfoRootInfoReader(TsPathUtil.RootedDirectoryPathFromNormalized("/"), CaseSensitivity.CaseSensitive);
        bool check(string path) => BuildUtil.isContentMapperVirtualFilePath(TsPathUtil.PathKeyFromCanonical(path), roots);

        foreach (var path in new[]
        {
            "/src/a.vue.0.ts", "/src/a.vue.1.tsx", "/src/a.vue.12.mts", "/src/a.vue.2.cts", "/src/a.vue.0.js", "/src/a.vue.0.jsx",
            "/src/a.vue.0.mjs", "/src/a.vue.0.cjs", "/src/a.vue.0.json", "/src/b.ts.0.ts", "/src/a.vue.0.1.ts", "/src/a.vue.+1.ts",
            "/src/a.vue.-1.ts", "/src/a.vue.001.ts",
        })
        {
            Assert.True(check(path), path);
        }
        foreach (var path in new[]
        {
            "/src/a.vue.ts", "/src/a.vue.0.txt", "/src/a.vue.0.d.ts", "/src/a.vue.0.d.mts", "/src/a.vue.0.d.cts", "/src/a.vue.0",
            "/src/a.vue..ts", "/src/a.vue.x.ts", "/src/a.vue.99999999999999999999.ts", "/src/a.vue.1.0.ts", "/src/b.vue.0.ts",
            "/src/a.vuex.0.ts", "/src/a.ts", "/src/.0.ts", "/src/..0.ts",
        })
        {
            Assert.False(check(path), path);
        }
    }

    [Fact]
    public void TestContentMapperVirtualFilePathsUseOriginalRoots()
    {
        var buildInfo = new BuildInfo
        {
            FileNames = ["./src/a.vue", "./src/b.vue"],
            Root = [new BuildInfoRoot { Start = 2 }],
            ResolvedRoot = [new BuildInfoResolvedRoot { Resolved = 2, Root = 1 }],
        };
        var roots = buildInfo.GetBuildInfoRootInfoReader(TsPathUtil.RootedDirectoryPathFromNormalized("/"), CaseSensitivity.CaseSensitive);

        Assert.True(BuildUtil.isContentMapperVirtualFilePath(TsPathUtil.PathKeyFromCanonical("/src/a.vue.0.ts"), roots));
        Assert.False(BuildUtil.isContentMapperVirtualFilePath(TsPathUtil.PathKeyFromCanonical("/src/b.vue.0.ts"), roots));
    }
}
