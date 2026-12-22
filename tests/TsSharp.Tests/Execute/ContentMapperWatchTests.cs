// Ported from TypeScript v7.1.2: tsc/internal/execute/tsctests/contentmapper_watch_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using TsSharp.Baselines.Tsc;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Execute;
using TsSharp.Execute.Tsc;
using TsSharp.FsWatch;
using TsSharp.TestUtil.ContentMapperTest;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Xunit;
using Watcher = TsSharp.Execute.Watcher;

namespace TsSharp.Tests.Execute;

public sealed class ContentMapperWatchTests
{
    /// <summary>Go: <c>recordingContentMapperSystem</c>.</summary>
    private sealed class recordingContentMapperSystem(TestSys sys, recordingContentMapperSpawner spawner) : ISystem
    {
        public TextWriter Writer() => sys.Writer();

        public TextWriter ErrorWriter() => sys.ErrorWriter();

        public IFS FS() => sys.FS();

        public RootedDirectoryPath DefaultLibraryPath() => sys.DefaultLibraryPath();

        public RootedDirectoryPath GetCurrentDirectory() => sys.GetCurrentDirectory();

        public bool WriteOutputIsTTY() => sys.WriteOutputIsTTY();

        public int GetWidthOfTerminal() => sys.GetWidthOfTerminal();

        public (string value, bool ok) GetEnvironmentVariable(string name) => sys.GetEnvironmentVariable(name);

        public DateTime Now() => sys.Now();

        public TimeSpan SinceStart() => sys.SinceStart();

        public (IGoReadWriteCloser rwc, Exception err) Spawn(string[] command, string dir, IGoWriter stderr) => spawner.Spawn(command, dir, stderr);
    }

    /// <summary>Go: <c>recordingContentMapperSpawner</c>; closed is Go's buffered channel (a semaphore here).</summary>
    private sealed class recordingContentMapperSpawner(Spawner inner, SemaphoreSlim closed = null) : Spawner
    {
        internal int spawns;
        internal int closes;

        public (IGoReadWriteCloser rwc, Exception err) Spawn(string[] command, string dir, IGoWriter stderr)
        {
            var (process, err) = inner.Spawn(command, dir, stderr);
            if (err != null)
            {
                return (null, err);
            }
            Interlocked.Increment(ref spawns);
            return (new recordingContentMapperProcess(process, this, closed), null);
        }
    }

    /// <summary>Go: <c>recordingContentMapperProcess</c>.</summary>
    private sealed class recordingContentMapperProcess(IGoReadWriteCloser inner, recordingContentMapperSpawner spawner, SemaphoreSlim closed) : IGoReadWriteCloser
    {
        private int once;

        public (int n, Exception err) Read(Span<byte> p) => inner.Read(p);

        public (int n, Exception err) Write(ReadOnlySpan<byte> p) => inner.Write(p);

        public Exception Close()
        {
            Exception err = null;
            if (Interlocked.Exchange(ref once, 1) == 0)
            {
                Interlocked.Increment(ref spawner.closes);
                err = inner.Close();
                closed?.Release();
            }
            return err;
        }
    }

    private static int load(ref int value) => Volatile.Read(ref value);

    /// <summary>Go: <c>&lt;-closed</c> (bounded, so a missing close fails instead of hanging).</summary>
    private static void receive(SemaphoreSlim closed) => Assert.True(closed.Wait(TimeSpan.FromSeconds(30)), "timed out waiting for a content mapper process to close");

    private static TestSys newSys(Dictionary<string, object> files, bool ignoreCase = false)
    {
        var input = new TscCase { IgnoreCase = ignoreCase };
        foreach (var (path, value) in files)
        {
            input.Files.Add(value is string content ? (path, content, null) : (path, null, ((symlinkTo)value).target));
        }
        return TestSys.newTestSys(input, false);
    }

    private sealed record symlinkTo(string target);

    private static RootedFilePath f(string path) => TsPathUtil.RootedFilePathFromNormalized(path);

    private static void send(TestSys sys, EventKind kind, string path) =>
        sys.mockWatchBackend.SendEvents([new Event { Kind = kind, Path = path }]);

    private static string packageJSON(string mapper) => ContentMapperTestUtil.PackageJSON(mapper);

    [Fact]
    public void TestContentMapperBuildLifecycle()
    {
        var testSys = newSys(new()
        {
            ["/home/src/workspaces/project/tsconfig.json"] = "{\n\t\t\t\"compilerOptions\": { \"composite\": true },\n\t\t\t\"contentMappers\": [{ \"package\": \"mapper\", \"extensions\": [\".vue\"] }]\n\t\t}",
            ["/home/src/workspaces/project/app.vue"] = "export const app = 1;",
            ["/home/src/workspaces/project/node_modules/mapper/package.json"] = packageJSON(ContentMapperTestUtil.VerbatimMapper),
        });
        var spawner = new recordingContentMapperSpawner(ContentMapperTestUtil.NewSpawner());
        var sys = new recordingContentMapperSystem(testSys, spawner);

        var result = ExecuteUtil.CommandLine(Context.Background, sys, ["--build", "--runExternalCode"], testSys);
        Assert.Null(result.Watcher);
        Assert.Equal(1, load(ref spawner.spawns));
        Assert.Equal(1, load(ref spawner.closes));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TestContentMapperOutputExtensionsIncrementalEmit(bool build, bool @override)
    {
        const string root = "/home/src/workspaces/project/";
        string config = "{\n\t\t\t\t\t\"compilerOptions\": {\n\t\t\t\t\t\t\"composite\": true, \"module\": \"preserve\",\n\t\t\t\t\t\t\"rewriteRelativeImportExtensions\": true, \"outDir\": \"dist\"\n\t\t\t\t\t},\n\t\t\t\t\t\"contentMappers\": [{ \"package\": \"mapper\", \"extensions\": [\".vue\"]";
        if (@override)
        {
            config += ", \"outputExtensions\": {\".vue\": \".js\"}";
        }
        config += "}]\n\t\t\t\t}";
        string manifest = replaceFirst(packageJSON(ContentMapperTestUtil.VerbatimMapper), "\"exec\":", "\"outputExtensions\": {\".vue\": \".js\"}, \"exec\":");
        var testSys = newSys(new()
        {
            [root + "tsconfig.json"] = config,
            [root + "app.vue"] = "export const app = 1;",
            [root + "main.ts"] = "export { app } from \"./app.vue\";",
            [root + "node_modules/mapper/package.json"] = manifest,
        });
        var sys = new recordingContentMapperSystem(testSys, new recordingContentMapperSpawner(ContentMapperTestUtil.NewSpawner()));
        string[] args = build ? ["--build", "--pretty", "false", "--runExternalCode"] : ["--pretty", "false", "--runExternalCode"];
        void run(string extension)
        {
            var result = ExecuteUtil.CommandLine(Context.Background, sys, args, testSys);
            Assert.True(result.Status == ExitStatus.Success, testSys.currentWrite.ToString());
            foreach (var file in new[] { "main.js", "main.d.ts" })
            {
                var (text, ok) = testSys.FS().ReadFile(f(root + "dist/" + file));
                Assert.True(ok);
                Assert.Contains("\"./app" + extension + "\"", text, StringComparison.Ordinal);
            }
        }
        run(".js");
        testSys.clearOutput();
        if (@override)
        {
            testSys.writeFileNoError(root + "tsconfig.json", replaceFirst(config, "\".js\"", "\".jsx\""));
        }
        else
        {
            testSys.writeFileNoError(root + "node_modules/mapper/package.json", replaceFirst(manifest, "\".js\"", "\".jsx\""));
        }
        run(".jsx");
    }

    private static string replaceFirst(string s, string oldValue, string newValue)
    {
        int i = s.IndexOf(oldValue, StringComparison.Ordinal);
        return i < 0 ? s : s[..i] + newValue + s[(i + oldValue.Length)..];
    }

    [Theory]
    [InlineData(false, "[\"**/*.vue\"]")]
    [InlineData(false, "[]")]
    [InlineData(true, "[\"**/*.vue\"]")]
    [InlineData(true, "[]")]
    public void TestContentMapperIncludeIncrementalEmit(bool build, string include)
    {
        const string root = "/home/src/workspaces/project/";
        const string config = "{\n\t\t\t\t\t\"compilerOptions\": {\n\t\t\t\t\t\t\"composite\": true, \"module\": \"preserve\",\n\t\t\t\t\t\t\"rewriteRelativeImportExtensions\": true, \"outDir\": \"dist\"\n\t\t\t\t\t},\n\t\t\t\t\t\"files\": [\"main.ts\", \"globals.d.ts\"],\n\t\t\t\t\t\"contentMappers\": [{\n\t\t\t\t\t\t\"package\": \"mapper\", \"extensions\": [\".vue\"],\n\t\t\t\t\t\t\"outputExtensions\": {\".vue\": \".js\"}\n\t\t\t\t\t}]\n\t\t\t\t}";
        var testSys = newSys(new()
        {
            [root + "tsconfig.json"] = config,
            [root + "main.ts"] = "export function dynamic(path: string) { return import(path); }",
            [root + "globals.d.ts"] = "interface Promise<T> {} declare const Promise: any;",
            [root + "node_modules/mapper/package.json"] = packageJSON(ContentMapperTestUtil.VerbatimMapper),
        });
        var sys = new recordingContentMapperSystem(testSys, new recordingContentMapperSpawner(ContentMapperTestUtil.NewSpawner()));
        string[] args = build ? ["--build", "--pretty", "false", "--runExternalCode"] : ["--pretty", "false", "--runExternalCode"];
        void run(bool runtimeMapping)
        {
            var result = ExecuteUtil.CommandLine(Context.Background, sys, args, testSys);
            var expected = ExitStatus.Success;
            if (!runtimeMapping)
            {
                expected = ExitStatus.DiagnosticsPresent_OutputsGenerated;
                Assert.Contains("TS18133", testSys.currentWrite.ToString(), StringComparison.Ordinal);
            }
            Assert.True(expected == result.Status, testSys.currentWrite.ToString());
            var (text, ok) = testSys.FS().ReadFile(f(root + "dist/main.js"));
            Assert.True(ok);
            Assert.Equal(runtimeMapping, text.Contains("\".vue\": \".js\"", StringComparison.Ordinal));
        }
        run(true);
        testSys.clearOutput();
        testSys.writeFileNoError(root + "tsconfig.json", replaceFirst(config, "\"extensions\":", "\"include\": " + include + ", \"extensions\":"));
        run(false);
        testSys.clearOutput();
        testSys.writeFileNoError(root + "tsconfig.json", config);
        run(true);
    }

    [Fact]
    public void TestContentMapperSupplementalDiagnosticUsesOriginalFileName()
    {
        var testSys = newSys(new()
        {
            ["/home/src/workspaces/project/tsconfig.json"] = "{\n\t\t\t\"compilerOptions\": { \"noEmit\": true },\n\t\t\t\"contentMappers\": [{ \"package\": \"mapper\", \"extensions\": [\".astro\"] }]\n\t\t}",
            ["/home/src/workspaces/project/app.astro"] = "const value: string = 1;",
            ["/home/src/workspaces/project/node_modules/mapper/package.json"] = packageJSON(ContentMapperTestUtil.SupplementalDiagnosticsMapper),
        });
        var sys = new recordingContentMapperSystem(testSys, new recordingContentMapperSpawner(ContentMapperTestUtil.NewSpawner()));

        var result = ExecuteUtil.CommandLine(Context.Background, sys, ["--pretty", "false", "--runExternalCode"], testSys);
        Assert.Equal(ExitStatus.DiagnosticsPresent_OutputsGenerated, result.Status);
        string output = testSys.currentWrite.ToString();
        Assert.Contains("app.astro(1,1): error TS2304", output, StringComparison.Ordinal);
        Assert.Contains("app.astro(1,7): error TS2322", output, StringComparison.Ordinal);
        Assert.DoesNotContain("app.astro.0.ts", output, StringComparison.Ordinal);
    }

    [Fact]
    public void TestContentMapperBuildDetectsNewPhysicalSupplementalFile()
    {
        const string supplementalFileName = "/home/src/workspaces/project/app.vue.0.ts";
        var testSys = newSys(new()
        {
            ["/home/src/workspaces/project/tsconfig.json"] = "{\n\t\t\t\"compilerOptions\": { \"incremental\": true },\n\t\t\t\"files\": [\"app.vue\"],\n\t\t\t\"contentMappers\": [{ \"package\": \"mapper\", \"extensions\": [\".vue\"] }]\n\t\t}",
            ["/home/src/workspaces/project/app.vue"] = "declare const value: number;",
            ["/home/src/workspaces/project/node_modules/mapper/package.json"] = packageJSON(ContentMapperTestUtil.SupplementalMapper),
        });
        var sys = new recordingContentMapperSystem(testSys, new recordingContentMapperSpawner(ContentMapperTestUtil.NewSpawner()));
        string[] args = ["--build", "--pretty", "false", "--runExternalCode"];
        var result = ExecuteUtil.CommandLine(Context.Background, sys, args, testSys);
        Assert.True(result.Status == ExitStatus.Success, testSys.currentWrite.ToString());

        testSys.clearOutput();
        testSys.writeFileNoError(supplementalFileName, "export {};\n");
        result = ExecuteUtil.CommandLine(Context.Background, sys, args, testSys);
        Assert.Equal(ExitStatus.DiagnosticsPresent_OutputsGenerated, result.Status);
        Assert.Contains("TS18069", testSys.currentWrite.ToString(), StringComparison.Ordinal);
        Assert.Contains("conflicts with an existing file", testSys.currentWrite.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void TestContentMapperBuildIdentityFailureExitStatus()
    {
        const string packageJSONPath = "/home/src/workspaces/project/node_modules/mapper/package.json";
        var testSys = newSys(new()
        {
            ["/home/src/workspaces/project/tsconfig.json"] = "{\n\t\t\t\"compilerOptions\": { \"composite\": true },\n\t\t\t\"contentMappers\": [{ \"package\": \"mapper\", \"extensions\": [\".vue\"] }]\n\t\t}",
            ["/home/src/workspaces/project/app.vue"] = "export const app = 1;",
            [packageJSONPath] = packageJSON(ContentMapperTestUtil.DynamicVerbatimMapper),
        });
        var sys = new recordingContentMapperSystem(testSys, new recordingContentMapperSpawner(ContentMapperTestUtil.NewSpawner()));
        string[] args = ["--build", "--runExternalCode"];
        var result = ExecuteUtil.CommandLine(Context.Background, sys, args, testSys);
        Assert.Equal(ExitStatus.Success, result.Status);

        testSys.writeFileNoError(packageJSONPath, "{\n\t\t\"name\": \"mapper\",\n\t\t\"version\": \"1.0.0\",\n\t\t\"typescript\": { \"contentMapper\": { \"exec\": [\"missing-mapper\"], \"dynamicConfig\": true } }\n\t}");
        result = ExecuteUtil.CommandLine(Context.Background, sys, args, testSys);
        Assert.Equal(ExitStatus.DiagnosticsPresent_OutputsSkipped, result.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestContentMapperWatchLifecycle(bool build)
    {
        string[] args = build ? ["--build", "--watch", "--runExternalCode"] : ["--watch", "--runExternalCode"];
        const string configFileName = "/home/src/workspaces/project/tsconfig.json";
        var testSys = newSys(new()
        {
            [configFileName] = "{\n\t\t\t\t\t\"compilerOptions\": { \"composite\": true },\n\t\t\t\t\t\"contentMappers\": [{ \"package\": \"mapper-a\", \"extensions\": [\".vue\"] }]\n\t\t\t\t}",
            ["/home/src/workspaces/project/app.vue"] = "export const app = 1;",
            ["/home/src/workspaces/project/node_modules/mapper-a/package.json"] = packageJSON(ContentMapperTestUtil.VerbatimMapper),
            ["/home/src/workspaces/project/node_modules/mapper-b/package.json"] = replaceFirst(packageJSON(ContentMapperTestUtil.VerbatimMapper), "\"version\": \"1.0.0\"", "\"version\": \"2.0.0\""),
        });
        var closed = new SemaphoreSlim(0, 3);
        var spawner = new recordingContentMapperSpawner(ContentMapperTestUtil.NewSpawner(), closed);
        var sys = new recordingContentMapperSystem(testSys, spawner);
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        try
        {
            var result = ExecuteUtil.CommandLine(ctx, sys, args, testSys);
            Assert.NotNull(result.Watcher);
            Assert.Equal(1, load(ref spawner.spawns));
            Assert.Equal(0, load(ref spawner.closes));

            testSys.writeFileNoError(configFileName, "{\n\t\t\t\t\"compilerOptions\": { \"composite\": true },\n\t\t\t\t\"contentMappers\": [{ \"package\": \"mapper-b\", \"extensions\": [\".vue\"] }]\n\t\t\t}");
            send(testSys, EventKind.EventUpdate, configFileName);
            result.Watcher.DoCycle(ctx);

            Assert.Equal(2, load(ref spawner.spawns));
            Assert.Equal(1, load(ref spawner.closes));
            receive(closed);

            testSys.writeFileNoError(configFileName, "{ \"compilerOptions\": { \"composite\": true } }");
            send(testSys, EventKind.EventUpdate, configFileName);
            result.Watcher.DoCycle(ctx);

            Assert.Equal(2, load(ref spawner.closes));
            receive(closed);

            testSys.writeFileNoError(configFileName, "{\n\t\t\t\t\"compilerOptions\": { \"composite\": true },\n\t\t\t\t\"contentMappers\": [{ \"package\": \"mapper-a\", \"extensions\": [\".vue\"] }]\n\t\t\t}");
            send(testSys, EventKind.EventUpdate, configFileName);
            result.Watcher.DoCycle(ctx);

            Assert.Equal(3, load(ref spawner.spawns));
            Assert.Equal(2, load(ref spawner.closes));
            cancel();
            receive(closed);
            Assert.Equal(3, load(ref spawner.closes));
        }
        finally
        {
            cancel();
        }
    }

    [Fact]
    public void TestContentMapperSupplementalCollisionWatch()
    {
        const string supplementalFileName = "/home/src/workspaces/project/app.vue.0.ts";
        var testSys = newSys(new()
        {
            ["/home/src/workspaces/project/tsconfig.json"] = "{\n\t\t\t\"compilerOptions\": { \"noLib\": true },\n\t\t\t\"contentMappers\": [{ \"package\": \"mapper\", \"extensions\": [\".vue\"] }]\n\t\t}",
            ["/home/src/workspaces/project/app.vue"] = "declare const value: number;",
            ["/home/src/workspaces/project/node_modules/mapper/package.json"] = packageJSON(ContentMapperTestUtil.SupplementalMapper),
        });
        var sys = new recordingContentMapperSystem(testSys, new recordingContentMapperSpawner(ContentMapperTestUtil.NewSpawner()));
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        try
        {
            var result = ExecuteUtil.CommandLine(ctx, sys, ["--watch", "--runExternalCode"], testSys);
            var w = (Watcher)result.Watcher;
            int fullBuilds = w.FullBuilds();

            testSys.writeFileNoError(supplementalFileName, "export {};\n");
            send(testSys, EventKind.EventUpdate, supplementalFileName);
            w.DoCycle(ctx);
            Assert.Equal(fullBuilds + 1, w.FullBuilds());

            Assert.Null(testSys.fsFromFileMap().Remove(TsPathUtil.RootedPathFromNormalized(supplementalFileName)));
            send(testSys, EventKind.EventUpdate, supplementalFileName);
            w.DoCycle(ctx);
            Assert.Equal(fullBuilds + 2, w.FullBuilds());
        }
        finally
        {
            cancel();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestDynamicContentMapperWatchDependency(bool build)
    {
        const string mapperConfigFileName = "/home/src/workspaces/project/mapper.config.json";
        var testSys = newSys(new()
        {
            ["/home/src/workspaces/project/tsconfig.json"] = "{\n\t\t\t\"compilerOptions\": { \"composite\": true },\n\t\t\t\"contentMappers\": [{ \"package\": \"mapper\", \"extensions\": [\".vue\"] }]\n\t\t}",
            [mapperConfigFileName] = "{ \"version\": 1 }",
            ["/home/src/workspaces/project/app.vue"] = "export const app = 1;",
            ["/home/src/workspaces/project/node_modules/mapper/package.json"] = packageJSON(ContentMapperTestUtil.DynamicVerbatimMapper),
        });
        var lifecycle = new ProjectLifecycle();
        var spawner = new recordingContentMapperSpawner(ContentMapperTestUtil.NewSpawnerWithProjectLifecycle(lifecycle));
        var sys = new recordingContentMapperSystem(testSys, spawner);
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        try
        {
            string[] args = build ? ["--build", "--watch", "--runExternalCode"] : ["--watch", "--runExternalCode"];
            var result = ExecuteUtil.CommandLine(ctx, sys, args, testSys);
            int fullBuilds = build ? 0 : ((Watcher)result.Watcher).FullBuilds();
            if (build)
            {
                Assert.Equal(1, lifecycle.Opens);
            }

            testSys.writeFileNoError(mapperConfigFileName, "{ \"version\": 2 }");
            send(testSys, EventKind.EventUpdate, mapperConfigFileName);
            result.Watcher.DoCycle(ctx);

            if (!build)
            {
                Assert.Equal(fullBuilds + 1, ((Watcher)result.Watcher).FullBuilds());
            }
            Assert.Equal(2, lifecycle.Opens);
            Assert.Equal(1, lifecycle.Closes);
            Assert.Equal(1, load(ref spawner.spawns));
            Assert.Equal(0, load(ref spawner.closes));
        }
        finally
        {
            cancel();
        }
    }

    [Fact]
    public void TestContentMapperMixedWatchBatchForcesFullRebuild()
    {
        const string mappedFileName = "/home/src/workspaces/project/app.vue";
        const string mainFileName = "/home/src/workspaces/project/main.ts";
        var testSys = newSys(new()
        {
            ["/home/src/workspaces/project/tsconfig.json"] = "{\n\t\t\t\"compilerOptions\": { \"noLib\": true },\n\t\t\t\"contentMappers\": [{ \"package\": \"mapper\", \"extensions\": [\".vue\"] }]\n\t\t}",
            [mappedFileName] = "export const marker = 1 as const;",
            [mainFileName] = "import { marker } from \"./app.vue\"; const check: 1 = marker;",
            ["/home/src/workspaces/project/node_modules/mapper/package.json"] = packageJSON(ContentMapperTestUtil.VerbatimMapper),
        });
        testSys.currentWrite.Clear();
        var sys = new recordingContentMapperSystem(testSys, new recordingContentMapperSpawner(ContentMapperTestUtil.NewSpawner()));
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        try
        {
            var result = ExecuteUtil.CommandLine(ctx, sys, ["--watch", "--pretty", "false", "--runExternalCode"], testSys);
            var w = (Watcher)result.Watcher;
            int fastBuilds = w.FastPathBuilds(), fullBuilds = w.FullBuilds();
            testSys.currentWrite.Clear();
            testSys.writeFileNoError(mappedFileName, "export const marker = 2 as const;");
            testSys.writeFileNoError(mainFileName, "import { marker } from \"./app.vue\"; const check: 2 = marker;");
            testSys.mockWatchBackend.SendEvents(
            [
                new Event { Kind = EventKind.EventUpdate, Path = mappedFileName },
                new Event { Kind = EventKind.EventUpdate, Path = mainFileName },
            ]);
            w.DoCycle(ctx);

            Assert.Equal(fullBuilds + 1, w.FullBuilds());
            Assert.Equal(fastBuilds, w.FastPathBuilds());
            Assert.DoesNotContain("Type '1' is not assignable to type '2'", testSys.currentWrite.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            cancel();
        }
    }

    [Fact]
    public void TestContentMapperBuildWatchSymlinkedManifestChange()
    {
        const string manifestTarget = "/home/src/workspaces/mapper/package.json";
        var testSys = newSys(new()
        {
            ["/home/src/workspaces/project/tsconfig.json"] = "{\n\t\t\t\"compilerOptions\": { \"composite\": true },\n\t\t\t\"contentMappers\": [{ \"package\": \"mapper\", \"extensions\": [\".vue\"] }]\n\t\t}",
            ["/home/src/workspaces/project/app.vue"] = "export const app = 1;",
            ["/home/src/workspaces/project/node_modules/mapper"] = new symlinkTo("/home/src/workspaces/mapper"),
            [manifestTarget] = packageJSON(ContentMapperTestUtil.VerbatimMapper),
        });
        var spawner = new recordingContentMapperSpawner(ContentMapperTestUtil.NewSpawner());
        var sys = new recordingContentMapperSystem(testSys, spawner);
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        try
        {
            var result = ExecuteUtil.CommandLine(ctx, sys, ["--build", "--watch", "--runExternalCode"], testSys);
            Assert.Equal(1, load(ref spawner.spawns));
            Assert.Equal(0, load(ref spawner.closes));

            string updatedManifest = replaceFirst(packageJSON(ContentMapperTestUtil.VerbatimMapper), "\"version\": \"1.0.0\"", "\"version\": \"2.0.0\"");
            testSys.writeFileNoError(manifestTarget, updatedManifest);
            send(testSys, EventKind.EventUpdate, manifestTarget);
            result.Watcher.DoCycle(ctx);

            Assert.Equal(2, load(ref spawner.spawns));
            Assert.Equal(1, load(ref spawner.closes));
        }
        finally
        {
            cancel();
        }
    }

    [Fact]
    public void TestContentMapperWatchManifestChangeIgnoresCase()
    {
        const string manifestTarget = "/home/src/workspaces/Mapper/package.json";
        const string manifestEvent = "/home/src/workspaces/mapper/package.json";
        var testSys = newSys(new()
        {
            ["/home/src/workspaces/project/tsconfig.json"] = "{\n\t\t\t\t\"contentMappers\": [{ \"package\": \"mapper\", \"extensions\": [\".vue\"] }]\n\t\t\t}",
            ["/home/src/workspaces/project/app.vue"] = "export const app = 1;",
            ["/home/src/workspaces/project/node_modules/mapper"] = new symlinkTo("/home/src/workspaces/Mapper"),
            [manifestTarget] = packageJSON(ContentMapperTestUtil.VerbatimMapper),
        }, ignoreCase: true);
        var spawner = new recordingContentMapperSpawner(ContentMapperTestUtil.NewSpawner());
        var sys = new recordingContentMapperSystem(testSys, spawner);
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        try
        {
            var result = ExecuteUtil.CommandLine(ctx, sys, ["--watch", "--runExternalCode"], testSys);
            Assert.Equal(1, load(ref spawner.spawns));
            Assert.Equal(0, load(ref spawner.closes));

            string updatedManifest = replaceFirst(packageJSON(ContentMapperTestUtil.VerbatimMapper), "\"version\": \"1.0.0\"", "\"version\": \"2.0.0\"");
            testSys.writeFileNoError(manifestEvent, updatedManifest);
            send(testSys, EventKind.EventUpdate, manifestEvent);
            result.Watcher.DoCycle(ctx);

            Assert.Equal(2, load(ref spawner.spawns));
            Assert.Equal(1, load(ref spawner.closes));
        }
        finally
        {
            cancel();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestContentMapperWatchNewUppercaseExtension(bool ignoreCase)
    {
        const string root = "/home/src/workspaces/project/";
        var testSys = newSys(new()
        {
            [root + "tsconfig.json"] = "{\n\t\t\t\t\t\t\t\"compilerOptions\":{\"listFiles\":true},\n\t\t\t\t\t\t\t\"contentMappers\":[{\"package\":\"mapper\",\"extensions\":[\".BOX\"]}]\n\t\t\t\t\t\t}",
            [root + "first.ts"] = "export const first = 1;",
            [root + "node_modules/mapper/package.json"] = packageJSON(ContentMapperTestUtil.VerbatimMapper),
        }, ignoreCase);
        var sys = new recordingContentMapperSystem(testSys, new recordingContentMapperSpawner(ContentMapperTestUtil.NewSpawner()));
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        try
        {
            var result = ExecuteUtil.CommandLine(ctx, sys, ["--watch", "--runExternalCode"], testSys);
            var w = (Watcher)result.Watcher;
            Assert.DoesNotContain("error TS", testSys.getOutput(false), StringComparison.Ordinal);

            string path = root + "new.BOX";
            testSys.writeFileNoError(path, "export const added = 2;");
            testSys.clearOutput();
            int builds = w.FullBuilds();
            send(testSys, EventKind.EventUpdate, path);
            w.DoCycle(ctx);
            Assert.Equal(builds + 1, w.FullBuilds());
            // The root-file set must refresh even if compiling the newly discovered file reports an error.
            Assert.Contains(path, testSys.getOutput(false), StringComparison.Ordinal);
        }
        finally
        {
            cancel();
        }
    }

    [Fact]
    public void TestContentMapperBuildWatchSymlinkedManifestDelete()
    {
        const string manifestTarget = "/home/src/workspaces/mapper/package.json";
        var testSys = newSys(new()
        {
            ["/home/src/workspaces/project/tsconfig.json"] = "{\n\t\t\t\"compilerOptions\": { \"composite\": true },\n\t\t\t\"contentMappers\": [{ \"package\": \"mapper\", \"extensions\": [\".vue\"] }]\n\t\t}",
            ["/home/src/workspaces/project/app.vue"] = "export const app = 1;",
            ["/home/src/workspaces/project/node_modules/mapper"] = new symlinkTo("/home/src/workspaces/mapper"),
            [manifestTarget] = packageJSON(ContentMapperTestUtil.VerbatimMapper),
        });
        var spawner = new recordingContentMapperSpawner(ContentMapperTestUtil.NewSpawner());
        var sys = new recordingContentMapperSystem(testSys, spawner);
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        try
        {
            var result = ExecuteUtil.CommandLine(ctx, sys, ["--build", "--watch", "--runExternalCode"], testSys);
            Assert.Equal(1, load(ref spawner.spawns));
            Assert.Equal(0, load(ref spawner.closes));

            testSys.clearOutput();
            Assert.Null(testSys.fsFromFileMap().Remove(TsPathUtil.RootedPathFromNormalized(manifestTarget)));
            send(testSys, EventKind.EventDelete, manifestTarget);
            result.Watcher.DoCycle(ctx);

            Assert.Equal(1, load(ref spawner.spawns));
            Assert.Equal(1, load(ref spawner.closes));
            Assert.Contains("The content mapper package 'mapper' could not be resolved.", testSys.currentWrite.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            cancel();
        }
    }

    [Fact]
    public void TestContentMapperBuildWatchSharedLifecycle()
    {
        const string mapperConfig = "{\n\t\t\"compilerOptions\": { \"composite\": true },\n\t\t\"contentMappers\": [{ \"package\": \"mapper\", \"extensions\": [\".vue\"] }]\n\t}";
        var testSys = newSys(new()
        {
            ["/home/src/workspaces/project/tsconfig.json"] = "{\n\t\t\t\"files\": [],\n\t\t\t\"references\": [{ \"path\": \"a\" }, { \"path\": \"b\" }]\n\t\t}",
            ["/home/src/workspaces/project/a/tsconfig.json"] = mapperConfig,
            ["/home/src/workspaces/project/a/app.vue"] = "export const a = 1;",
            ["/home/src/workspaces/project/b/tsconfig.json"] = mapperConfig,
            ["/home/src/workspaces/project/b/app.vue"] = "export const b = 1;",
            ["/home/src/workspaces/project/node_modules/mapper/package.json"] = packageJSON(ContentMapperTestUtil.VerbatimMapper),
        });
        var spawner = new recordingContentMapperSpawner(ContentMapperTestUtil.NewSpawner());
        var sys = new recordingContentMapperSystem(testSys, spawner);
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        try
        {
            var result = ExecuteUtil.CommandLine(ctx, sys, ["--build", "--watch", "--runExternalCode"], testSys);
            Assert.NotNull(result.Watcher);
            Assert.Equal(1, load(ref spawner.spawns));
            Assert.Equal(0, load(ref spawner.closes));

            foreach (var project in new[] { "a", "b" })
            {
                string configFileName = "/home/src/workspaces/project/" + project + "/tsconfig.json";
                testSys.writeFileNoError(configFileName, "{ \"compilerOptions\": { \"composite\": true } }");
                send(testSys, EventKind.EventUpdate, configFileName);
                result.Watcher.DoCycle(ctx);
                Assert.Equal(project == "a" ? 0 : 1, load(ref spawner.closes));
            }
        }
        finally
        {
            cancel();
        }
    }
}
