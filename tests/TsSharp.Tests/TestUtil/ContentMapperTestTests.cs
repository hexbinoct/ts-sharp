// Ported from TypeScript v7.1.2: tsc/internal/testutil/contentmappertest/mapper_test.go
// TestOutOfProcess: Go re-runs the test binary as the mapper subprocess (TestMain + an environment variable) and talks
// to it over the child's stdio. The .NET test host has no TestMain hook, so the mapper here runs on a thread at the
// far end of real OS pipes (AnonymousPipe streams through StreamReadWriteCloser) instead of in a separate process; the
// host side is the same production code path (no in-memory GoNet.Pipe).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.IO.Pipes;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.TestUtil.ContentMapperTest;
using TsSharp.TsPath;
using Xunit;
using Locale = TsSharp.Localization.Locale;

namespace TsSharp.Tests.TestUtil;

public sealed class ContentMapperTestTests
{
    private static Mapper testMapper() => new()
    {
        Package = ContentMapperTestUtil.PackageName,
        Extensions = [".box"],
        Name = ContentMapperTestUtil.PackageName,
        Version = "1.0.0",
        Exec = [ContentMapperTestUtil.TransformingMapper],
        CompilerOptions = ContentMapperTestUtil.DeclaredOptions,
        PackageDirectory = TsPathUtil.RootedDirectoryPathFromNormalized("/node_modules/" + ContentMapperTestUtil.PackageName),
    };

    private static Request transformRequest() => new()
    {
        FileName = TsPathUtil.RootedFilePathFromNormalized("/app.box"),
        Content = "export const version = #{target};\n",
    };

    [Fact]
    public void TestOutOfProcess()
    {
        Host host = ContentMapperUtil.NewHost(Context.Background, new pipeSpawner(), Locale.Default);
        try
        {
            Mapper mapper = testMapper();
            Request request = transformRequest();
            var compilerOptions = new CompilerOptions { Target = ScriptTarget.ES2020 };
            Project project = host.Project(new ProjectSpec
            {
                ConfigFileName = TsPathUtil.RootedFilePathFromNormalized("/tsconfig.json"),
                Mappers = [mapper],
                CompilerOptions = compilerOptions,
            });
            try
            {
                var (result, err) = project.Transform(mapper, request);
                Assert.Null(err);
                Assert.True(result.Text.Contains("export const version = 7;", StringComparison.Ordinal), "got " + result.Text);
                Assert.NotNull(result.Mappings);
            }
            finally
            {
                project.Close();
            }
        }
        finally
        {
            host.Close();
        }
    }

    /// <summary>Go: <c>execSpawner</c> + <c>process</c> — the mapper's "stdin" and "stdout" are OS pipes.</summary>
    private sealed class pipeSpawner : Spawner
    {
        public (IGoReadWriteCloser rwc, Exception err) Spawn(string[] command, string dir, IGoWriter stderr)
        {
            var stdin = new AnonymousPipeServerStream(PipeDirection.Out);
            var stdout = new AnonymousPipeServerStream(PipeDirection.In);
            var childStdin = new AnonymousPipeClientStream(PipeDirection.In, stdin.ClientSafePipeHandle);
            var childStdout = new AnonymousPipeClientStream(PipeDirection.Out, stdout.ClientSafePipeHandle);
            var child = new StreamReadWriteCloser(childStdin, childStdout);
            GoRoutine.Go(() =>
            {
                _ = ContentMapperTestUtil.Serve(Context.Background, child);
                _ = child.Close();
            });
            return (new StreamReadWriteCloser(stdout, stdin, () =>
            {
                // Go: process.Close kills the subprocess; closing our ends gives the server EOF.
                _ = child.Close();
                return null;
            }), null);
        }
    }
}
