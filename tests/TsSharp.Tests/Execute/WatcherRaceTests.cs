// Ported from TypeScript v7.1.2: tsc/internal/execute/tsctests/watcher_race_test.go and the non-baseline tests of
// tscbuild_test.go (TestBuildCancellationAcrossReferencesAndRetry, TestBuildStatusStopsOnCancellation).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Baselines.Tsc;
using TsSharp.Core;
using TsSharp.Execute;
using TsSharp.Execute.Build;
using TsSharp.Execute.Tsc;
using TsSharp.FsWatch;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Xunit;
using Watcher = TsSharp.Execute.Watcher;

namespace TsSharp.Tests.Execute;

/// <summary>Go: <c>cancellingBuildFS</c> (tscbuild_test.go).</summary>
internal sealed class cancellingBuildFS(IFS inner, Action cancel, RootedFilePath cancelPath) : forwardingFS(inner)
{
    internal RootedFilePath cancelPath = cancelPath;
    private int onceDone;
    private int cancelled;
    internal long configReads;
    internal long postCancelDirectoryReads;

    public override (string contents, bool ok) ReadFile(RootedFilePath path)
    {
        var result = inner.ReadFile(path);
        if (path.BaseName() == "tsconfig.json")
        {
            Interlocked.Increment(ref configReads);
        }
        if (path == cancelPath && Interlocked.Exchange(ref onceDone, 1) == 0)
        {
            cancel();
            Volatile.Write(ref cancelled, 1);
        }
        return result;
    }

    public override bool DirectoryExists(RootedDirectoryPath path)
    {
        if (Volatile.Read(ref cancelled) != 0)
        {
            Interlocked.Increment(ref postCancelDirectoryReads);
        }
        return inner.DirectoryExists(path);
    }
}

/// <summary>Go: <c>cancellingBuildSystem</c>: a TestSys with another FS (and the TestSys output).</summary>
internal sealed class cancellingBuildSystem(TestSys sys, IFS fs) : ISystem
{
    public System.IO.TextWriter Writer() => sys.Writer();

    public System.IO.TextWriter ErrorWriter() => sys.ErrorWriter();

    public IFS FS() => fs;

    public RootedDirectoryPath DefaultLibraryPath() => sys.DefaultLibraryPath();

    public RootedDirectoryPath GetCurrentDirectory() => sys.GetCurrentDirectory();

    public bool WriteOutputIsTTY() => sys.WriteOutputIsTTY();

    public int GetWidthOfTerminal() => sys.GetWidthOfTerminal();

    public (string value, bool ok) GetEnvironmentVariable(string name) => sys.GetEnvironmentVariable(name);

    public DateTime Now() => sys.Now();

    public TimeSpan SinceStart() => sys.SinceStart();

    public (IGoReadWriteCloser rwc, Exception err) Spawn(string[] command, string dir, IGoWriter stderr) => sys.Spawn(command, dir, stderr);
}

public sealed class WatcherRaceTests
{
    /// <summary>ISystem.Now is in UTC, so that --build can compare it with the times of files; people see their own time.</summary>
    [Fact]
    public void StatusTimeIsLocal()
    {
        var local = new DateTime(2026, 7, 1, 15, 4, 5, DateTimeKind.Local);
        Assert.Equal("03:04:05 PM", TscUtil.formatStatusTime(local.ToUniversalTime()));
        Assert.Equal("03:04:05 PM", TscUtil.formatStatusTime(local));
    }

    private static RootedFilePath f(string path) => TsPathUtil.RootedFilePathFromNormalized(path);

    /// <summary>
    /// createTestWatcher sets up a minimal project with a tsconfig and returns a Watcher ready for concurrent testing,
    /// plus the TestSys for file manipulation.
    /// </summary>
    private static (Watcher w, TestSys sys) createTestWatcher()
    {
        var sys = WatchShallowTests.newSys("", new()
        {
            ["/home/src/workspaces/project/a.ts"] = "const a: number = 1;",
            ["/home/src/workspaces/project/b.ts"] = "import { a } from \"./a\"; export const b = a;",
            ["/home/src/workspaces/project/tsconfig.json"] = "{}",
        });
        var result = ExecuteUtil.CommandLine(Context.Background, sys, ["--watch"], sys);
        Assert.NotNull(result.Watcher);
        return ((Watcher)result.Watcher, sys);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestWatchCycleStopsWithCancelledContext(bool build)
    {
        string[] args = build ? ["--build", "--watch"] : ["--watch"];
        var sys = WatchShallowTests.newSys("", new()
        {
            ["/home/src/workspaces/project/tsconfig.json"] = "{\"compilerOptions\":{\"composite\":true,\"outDir\":\"out\"}}",
            ["/home/src/workspaces/project/a.ts"] = "export const a = 1;",
        });
        var result = ExecuteUtil.CommandLine(Context.Background, sys, args, sys);
        Assert.NotNull(result.Watcher);
        var (output, ok) = sys.FS().ReadFile(f("/home/src/workspaces/project/out/a.js"));
        Assert.True(ok);
        sys.writeFileNoError("/home/src/workspaces/project/a.ts", "export const a = 2;");
        WatchShallowTests.send(sys, (EventKind.EventUpdate, "/home/src/workspaces/project/a.ts"));
        sys.clearOutput();
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        cancel();
        result.Watcher.DoCycle(ctx);
        var (after, ok2) = sys.FS().ReadFile(f("/home/src/workspaces/project/out/a.js"));
        Assert.True(ok2);
        Assert.Equal(output, after);
        Assert.Equal(0, sys.currentWrite.Length);

        result.Watcher.DoCycle(Context.Background);
        (after, ok2) = sys.FS().ReadFile(f("/home/src/workspaces/project/out/a.js"));
        Assert.True(ok2);
        Assert.Contains("a = 2", after, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestBuildWatchSkipsReconciliationAfterCancellation(bool cancelConfig)
    {
        const string config = "/home/src/workspaces/project/tsconfig.json";
        const string source = "/home/src/workspaces/project/a.ts";
        var sys = WatchShallowTests.newSys("", new()
        {
            [config] = "{\"compilerOptions\":{\"composite\":true},\"files\":[\"a.ts\"]}",
            [source] = "export const a = 1;",
        });
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        try
        {
            var fs = new cancellingBuildFS(sys.FS(), cancel, default);
            var wrapped = new cancellingBuildSystem(sys, fs);
            var orchestrator = BuildUtil.NewOrchestrator(new Options
            {
                Sys = wrapped,
                Command = TsOptionsUtil.ParseBuildCommandLine(["--watch"], wrapped.FS(), sys.GetCurrentDirectory()),
                Testing = sys,
            });
            var result = orchestrator.Build(Context.Background, "");
            Assert.Equal(ExitStatus.Success, result.Result.Status);
            Assert.NotNull(result.Result.Watcher);
            var changed = f(source);
            if (cancelConfig)
            {
                changed = f(config);
                sys.writeFileNoError(config, "{\"compilerOptions\":{\"composite\":true,\"strict\":true},\"files\":[\"a.ts\"]}");
            }
            else
            {
                sys.writeFileNoError(source, "export const a = 2;");
            }
            fs.cancelPath = changed;
            WatchShallowTests.send(sys, (EventKind.EventUpdate, changed.AsString()));
            sys.clearOutput();

            orchestrator.DoCycle(ctx);

            Assert.Same(Context.Canceled, ctx.Err());
            Assert.Equal(0, Interlocked.Read(ref fs.postCancelDirectoryReads));
            Assert.DoesNotContain("Watching for file changes.", sys.currentWrite.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            cancel();
        }
    }

    private static void runConcurrently(params Action[] actions)
    {
        var threads = new List<Thread>();
        Exception failure = null;
        foreach (var action in actions)
        {
            var t = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    Interlocked.CompareExchange(ref failure, e, null);
                }
            }, 64 * 1024 * 1024);
            t.Start();
            threads.Add(t);
        }
        foreach (var t in threads)
        {
            t.Join();
        }
        if (failure != null)
        {
            throw new InvalidOperationException("a concurrent worker failed", failure);
        }
    }

    private static Action[] repeat(int count, Func<int, Action> make)
    {
        var actions = new Action[count];
        for (int i = 0; i < count; i++)
        {
            actions[i] = make(i);
        }
        return actions;
    }

    /// <summary>
    /// TestWatcherConcurrentDoCycle calls DoCycle from multiple goroutines while modifying source files, exposing data
    /// races on Watcher fields such as configModified, program, config, and the underlying FileWatcher state.
    /// </summary>
    [Fact]
    public void TestWatcherConcurrentDoCycle()
    {
        var (w, sys) = createTestWatcher();
        runConcurrently(repeat(8, i => () =>
        {
            for (int j = 0; j < 10; j++)
            {
                sys.fsFromFileMap().WriteFile(f("/home/src/workspaces/project/a.ts"), "const a: number = " + (i * 10 + j) + ";");
                w.DoCycle(Context.Background);
            }
        }));
    }

    /// <summary>
    /// TestWatcherDoCycleWithConcurrentStateReads calls DoCycle from multiple goroutines, some modifying files and some
    /// not, to test concurrent access to all Watcher and FileWatcher state.
    /// </summary>
    [Fact]
    public void TestWatcherDoCycleWithConcurrentStateReads()
    {
        var (w, sys) = createTestWatcher();
        runConcurrently(
        [
            .. repeat(4, i => () =>
            {
                for (int j = 0; j < 15; j++)
                {
                    sys.fsFromFileMap().WriteFile(f("/home/src/workspaces/project/a.ts"), "const a: number = " + (i * 15 + j) + ";");
                    w.DoCycle(Context.Background);
                }
            }),
            .. repeat(8, _ => () =>
            {
                for (int k = 0; k < 50; k++)
                {
                    w.DoCycle(Context.Background);
                    w.DoCycle(Context.Background);
                    w.DoCycle(Context.Background);
                    w.DoCycle(Context.Background);
                }
            }),
        ]);
    }

    /// <summary>
    /// TestWatcherConcurrentFileChangesAndDoCycle creates, modifies, and deletes files from multiple goroutines while
    /// DoCycle runs, testing races between FS mutations and watch state updates.
    /// </summary>
    [Fact]
    public void TestWatcherConcurrentFileChangesAndDoCycle()
    {
        var (w, sys) = createTestWatcher();
        runConcurrently(
        [
            .. repeat(4, i => () =>
            {
                for (int j = 0; j < 20; j++)
                {
                    sys.fsFromFileMap().WriteFile(f("/home/src/workspaces/project/gen_" + i + "_" + j + ".ts"), "export const x" + i + "_" + j + " = " + j + ";");
                }
            }),
            () =>
            {
                for (int j = 0; j < 20; j++)
                {
                    sys.fsFromFileMap().Remove(f("/home/src/workspaces/project/gen_0_" + j + ".ts").AsPath());
                }
            },
            .. repeat(4, _ => () =>
            {
                for (int k = 0; k < 10; k++)
                {
                    w.DoCycle(Context.Background);
                }
            }),
        ]);
    }

    /// <summary>
    /// TestWatcherRapidConfigChanges modifies tsconfig.json rapidly from multiple goroutines while DoCycle runs, testing
    /// races on config-related fields.
    /// </summary>
    [Fact]
    public void TestWatcherRapidConfigChanges()
    {
        var (w, sys) = createTestWatcher();
        string[] configs =
        [
            "{}",
            "{\"compilerOptions\": {\"strict\": true}}",
            "{\"compilerOptions\": {\"target\": \"ES2020\"}}",
            "{\"compilerOptions\": {\"noEmit\": true}}",
        ];
        runConcurrently(
        [
            .. repeat(3, i => () =>
            {
                for (int j = 0; j < 10; j++)
                {
                    sys.fsFromFileMap().WriteFile(f("/home/src/workspaces/project/tsconfig.json"), configs[(i + j) % configs.Length]);
                    w.DoCycle(Context.Background);
                }
            }),
            .. repeat(2, i => () =>
            {
                for (int j = 0; j < 15; j++)
                {
                    sys.fsFromFileMap().WriteFile(f("/home/src/workspaces/project/a.ts"), "const a: number = " + (i * 15 + j) + ";");
                    w.DoCycle(Context.Background);
                }
            }),
            .. repeat(4, _ => () =>
            {
                for (int k = 0; k < 30; k++)
                {
                    w.DoCycle(Context.Background);
                    w.DoCycle(Context.Background);
                }
            }),
        ]);
    }

    /// <summary>TestWatcherConcurrentDoCycleNoChanges calls DoCycle from many goroutines when no files have changed.</summary>
    [Fact]
    public void TestWatcherConcurrentDoCycleNoChanges()
    {
        var (w, _) = createTestWatcher();
        runConcurrently(repeat(16, _ => () =>
        {
            for (int k = 0; k < 50; k++)
            {
                w.DoCycle(Context.Background);
            }
        }));
    }

    /// <summary>
    /// TestWatcherAlternatingModifyAndDoCycle alternates between modifying a file and calling DoCycle from different
    /// goroutines.
    /// </summary>
    [Fact]
    public void TestWatcherAlternatingModifyAndDoCycle()
    {
        var (w, sys) = createTestWatcher();
        runConcurrently(
        [
            () =>
            {
                for (int j = 0; j < 100; j++)
                {
                    sys.fsFromFileMap().WriteFile(f("/home/src/workspaces/project/a.ts"), "const a: number = " + j + ";");
                }
            },
            .. repeat(4, _ => () =>
            {
                for (int k = 0; k < 25; k++)
                {
                    w.DoCycle(Context.Background);
                }
            }),
            .. repeat(4, _ => () =>
            {
                for (int k = 0; k < 100; k++)
                {
                    w.DoCycle(Context.Background);
                }
            }),
        ]);
    }

    [Fact]
    public void TestBuildWatchStopsWhenContextIsCancelled()
    {
        var sys = WatchShallowTests.newSys("", new()
        {
            ["/home/src/workspaces/project/tsconfig.json"] = "{\"compilerOptions\":{\"composite\":true},\"files\":[\"index.ts\"]}",
            ["/home/src/workspaces/project/index.ts"] = "export const x = 1;",
        });
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        cancel();

        var result = ExecuteUtil.CommandLine(ctx, sys, ["--build", "--watch"], sys);
        Assert.Equal(ExitStatus.Cancelled, result.Status);
        Assert.Null(result.Watcher);
    }

    [Fact]
    public void TestWatcherStartsFromExistingBuildInfo()
    {
        var sys = WatchShallowTests.newSys("", new()
        {
            ["/home/src/workspaces/project/index.ts"] = "export const x: number = 1;",
            ["/home/src/workspaces/project/tsconfig.json"] = "{\"compilerOptions\":{\"composite\":true},\"files\":[\"index.ts\"]}",
        });

        var result = ExecuteUtil.CommandLine(Context.Background, sys, ["-p", "tsconfig.json", "--pretty", "false"], sys);
        Assert.Equal(ExitStatus.Success, result.Status);
        Assert.True(sys.fsFromFileMap().FileExists(f("/home/src/workspaces/project/tsconfig.tsbuildinfo")));

        sys.clearOutput();
        result = ExecuteUtil.CommandLine(Context.Background, sys, ["--watch", "--noEmit", "--pretty", "false"], sys);
        Assert.Equal(ExitStatus.Success, result.Status);
        Assert.NotNull(result.Watcher);
    }

    [Fact]
    public void TestWatcherRebuildsWhenJsxImportSourcePragmaChanges()
    {
        var sys = WatchShallowTests.newSys("", new()
        {
            ["/home/src/workspaces/project/index.tsx"] = "/** @jsxImportSource foo */\nexport const x = <div />;",
            ["/home/src/workspaces/project/tsconfig.json"] = "{\n\t\t\t\t\"compilerOptions\":{\"jsx\":\"react-jsx\",\"module\":\"esnext\",\"moduleResolution\":\"bundler\",\"noEmit\":true},\n\t\t\t\t\"files\":[\"index.tsx\"]\n\t\t\t}",
        });
        var result = ExecuteUtil.CommandLine(Context.Background, sys, ["--watch", "--pretty", "false"], sys);
        Assert.NotNull(result.Watcher);
        var w = (Watcher)result.Watcher;

        sys.currentWrite.Clear();
        sys.fsFromFileMap().WriteFile(f("/home/src/workspaces/project/index.tsx"), "/** @jsxImportSource bar */\nexport const x = <div />;");
        WatchShallowTests.send(sys, (EventKind.EventUpdate, "/home/src/workspaces/project/index.tsx"));
        w.DoCycle(Context.Background);

        string output = sys.currentWrite.ToString();
        Assert.Contains("bar/jsx-runtime", output, StringComparison.Ordinal);
        Assert.DoesNotContain("foo/jsx-runtime", output, StringComparison.Ordinal);
    }

    /// <summary>
    /// TestWatcherUpdateProgramFastPath verifies that the UpdateProgram optimization produces correct compilation
    /// results for body-only edits (fast path) and correctly falls back to full NewProgram when the set of imported
    /// modules changes.
    /// </summary>
    [Fact]
    public void TestWatcherUpdateProgramFastPath()
    {
        var sys = WatchShallowTests.newSys("", new()
        {
            ["/home/src/workspaces/project/a.ts"] = "export const a: number = 1;",
            ["/home/src/workspaces/project/b.ts"] = "import { a } from \"./a\"; export const b = a;",
            ["/home/src/workspaces/project/c.ts"] = "export const c: number = 10;",
            ["/home/src/workspaces/project/tsconfig.json"] = "{}",
        });
        var result = ExecuteUtil.CommandLine(Context.Background, sys, ["--watch"], sys);
        Assert.NotNull(result.Watcher);
        var w = (Watcher)result.Watcher;

        string editAndCycle(string path, string content)
        {
            sys.currentWrite.Clear();
            sys.fsFromFileMap().WriteFile(f(path), content);
            WatchShallowTests.send(sys, (EventKind.EventUpdate, path));
            w.DoCycle(Context.Background);
            return sys.currentWrite.ToString();
        }

        // Body-only edit — should use UpdateProgram fast path, no errors
        int fast = w.FastPathBuilds(), full = w.FullBuilds();
        string output = editAndCycle("/home/src/workspaces/project/a.ts", "export const a: number = 2;");
        Assert.Contains("Found 0 errors", output, StringComparison.Ordinal);
        Assert.Equal(fast + 1, w.FastPathBuilds());
        Assert.Equal(full, w.FullBuilds());

        // Introduce a type error via body-only edit — fast path should detect it
        fast = w.FastPathBuilds();
        full = w.FullBuilds();
        output = editAndCycle("/home/src/workspaces/project/a.ts", "export const a: number = \"not a number\";");
        Assert.DoesNotContain("Found 0 errors", output, StringComparison.Ordinal);
        Assert.Equal(fast + 1, w.FastPathBuilds());
        Assert.Equal(full, w.FullBuilds());

        // Fix the type error — fast path should clear it
        output = editAndCycle("/home/src/workspaces/project/a.ts", "export const a: number = 3;");
        Assert.Contains("Found 0 errors", output, StringComparison.Ordinal);

        // Change b.ts's imported module (./a -> ./c): must fall back to a full NewProgram rebuild.
        fast = w.FastPathBuilds();
        full = w.FullBuilds();
        output = editAndCycle("/home/src/workspaces/project/b.ts", "import { c } from \"./c\"; export const b = c;");
        Assert.Contains("Found 0 errors", output, StringComparison.Ordinal);
        Assert.Equal(full + 1, w.FullBuilds());
        Assert.Equal(fast, w.FastPathBuilds());

        // Body edit after import change — should use fast path again, no errors
        fast = w.FastPathBuilds();
        full = w.FullBuilds();
        output = editAndCycle("/home/src/workspaces/project/b.ts", "import { c } from \"./c\"; export const b = c + 1;");
        Assert.Contains("Found 0 errors", output, StringComparison.Ordinal);
        Assert.Equal(fast + 1, w.FastPathBuilds());
        Assert.Equal(full, w.FullBuilds());
    }

    /// <summary>
    /// TestWatcherOverflowForcesFullRebuild verifies that an event-queue overflow forces a full NewProgram rebuild
    /// rather than reusing the existing program via the single-file UpdateProgram fast path.
    /// </summary>
    [Fact]
    public void TestWatcherOverflowForcesFullRebuild()
    {
        var sys = WatchShallowTests.newSys("", new()
        {
            ["/home/src/workspaces/project/index.ts"] = "import { dep } from \"./dep\"; export const x = dep;",
            ["/home/src/workspaces/project/tsconfig.json"] = "{\n\t\t\t\t\"compilerOptions\":{\"noLib\":true,\"moduleResolution\":\"bundler\",\"module\":\"esnext\",\"outDir\":\"out\"},\n\t\t\t\t\"files\":[\"index.ts\"]\n\t\t\t}",
        });
        var result = ExecuteUtil.CommandLine(Context.Background, sys, ["--watch", "--pretty", "false"], sys);
        Assert.NotNull(result.Watcher);
        var w = (Watcher)result.Watcher;
        var fs = sys.fsFromFileMap();

        Assert.False(fs.FileExists(f("/home/src/workspaces/project/out/dep.js")));

        fs.WriteFile(f("/home/src/workspaces/project/dep.ts"), "export const dep: number = 1;");
        int full = w.FullBuilds();
        sys.mockWatchBackend.SendOverflow();
        w.DoCycle(Context.Background);

        Assert.Equal(full + 1, w.FullBuilds());
        Assert.True(fs.FileExists(f("/home/src/workspaces/project/out/dep.js")));
    }

    /// <summary>
    /// TestWatcherNonSourceDependencyForcesFullRebuild verifies that when a non-source build dependency changes in the
    /// same cycle as a source edit, the single-file fast path is rejected.
    /// </summary>
    [Fact]
    public void TestWatcherNonSourceDependencyForcesFullRebuild()
    {
        var sys = WatchShallowTests.newSys("", new()
        {
            ["/home/src/workspaces/project/index.ts"] = "import { dep } from \"./dep\"; export const x = dep;",
            ["/home/src/workspaces/project/tsconfig.json"] = "{\n\t\t\t\t\"compilerOptions\":{\"noLib\":true,\"moduleResolution\":\"bundler\",\"module\":\"esnext\",\"outDir\":\"out\"},\n\t\t\t\t\"files\":[\"index.ts\"]\n\t\t\t}",
        });
        var result = ExecuteUtil.CommandLine(Context.Background, sys, ["--watch", "--pretty", "false"], sys);
        Assert.NotNull(result.Watcher);
        var w = (Watcher)result.Watcher;
        var fs = sys.fsFromFileMap();

        Assert.False(fs.FileExists(f("/home/src/workspaces/project/out/dep.js")));

        fs.WriteFile(f("/home/src/workspaces/project/index.ts"), "import { dep } from \"./dep\"; export const x = dep + 0;");
        fs.WriteFile(f("/home/src/workspaces/project/dep.ts"), "export const dep: number = 1;");
        int full = w.FullBuilds();
        WatchShallowTests.send(sys,
            (EventKind.EventUpdate, "/home/src/workspaces/project/index.ts"),
            (EventKind.EventUpdate, "/home/src/workspaces/project/dep.ts"));
        w.DoCycle(Context.Background);

        Assert.Equal(full + 1, w.FullBuilds());
        Assert.True(fs.FileExists(f("/home/src/workspaces/project/out/dep.js")));
    }

    public static TheoryData<string, long, bool> CancellationAcrossReferencesCases()
    {
        var data = new TheoryData<string, long, bool>();
        foreach (var (cancelPath, configReads) in new (string, long)[]
        {
            ("", 0),
            ("/home/src/workspaces/project/tsconfig.json", 1),
            ("/home/src/workspaces/project/middle/tsconfig.json", 2),
            ("/home/src/workspaces/project/leaf/a.ts", 3),
        })
        {
            foreach (var singleThreaded in new[] { false, true })
            {
                data.Add(cancelPath, configReads, singleThreaded);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(CancellationAcrossReferencesCases))]
    public void TestBuildCancellationAcrossReferencesAndRetry(string cancelPath, long configReads, bool singleThreaded)
    {
        var sys = WatchShallowTests.newSys("", new()
        {
            ["/home/src/workspaces/project/tsconfig.json"] = "{\"files\":[],\"references\":[{\"path\":\"./middle\"}]}",
            ["/home/src/workspaces/project/middle/tsconfig.json"] = "{\"compilerOptions\":{\"composite\":true},\"references\":[{\"path\":\"../leaf\"}]}",
            ["/home/src/workspaces/project/middle/b.ts"] = "import { a } from \"../leaf/a\"; export const b = a;",
            ["/home/src/workspaces/project/leaf/tsconfig.json"] = "{\"compilerOptions\":{\"composite\":true}}",
            ["/home/src/workspaces/project/leaf/a.ts"] = "export const a = 1;",
        });
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        try
        {
            var fs = new cancellingBuildFS(sys.FS(), cancel, cancelPath == "" ? default : f(cancelPath));
            var wrapped = new cancellingBuildSystem(sys, fs);
            if (cancelPath == "")
            {
                cancel();
            }
            string[] args = singleThreaded ? ["--extendedDiagnostics", "--singleThreaded"] : ["--extendedDiagnostics"];
            var orchestrator = BuildUtil.NewOrchestrator(new Options
            {
                Sys = wrapped,
                Command = TsOptionsUtil.ParseBuildCommandLine(args, wrapped.FS(), sys.GetCurrentDirectory()),
                Testing = sys,
            });
            var result = orchestrator.Build(ctx, "");
            Assert.Equal(ExitStatus.Cancelled, result.Result.Status);
            Assert.Equal(0, result.Errors?.Count ?? 0);
            Assert.Equal(configReads, Interlocked.Read(ref fs.configReads));
            if (configReads < 3)
            {
                Assert.Empty(orchestrator.Order());
            }
            Assert.DoesNotContain("Total time:", sys.currentWrite.ToString(), StringComparison.Ordinal);
            Assert.False(wrapped.FS().FileExists(f("/home/src/workspaces/project/leaf/a.js")));
            Assert.False(wrapped.FS().FileExists(f("/home/src/workspaces/project/middle/b.js")));

            result = orchestrator.Build(Context.Background, "");
            Assert.Equal(ExitStatus.Success, result.Result.Status);
            Assert.Equal(0, result.Errors?.Count ?? 0);
            Assert.True(wrapped.FS().FileExists(f("/home/src/workspaces/project/leaf/a.js")));
            Assert.True(wrapped.FS().FileExists(f("/home/src/workspaces/project/middle/b.js")));
        }
        finally
        {
            cancel();
        }
    }

    /// <summary>Go: <c>cancellingBuildStatusFS</c>.</summary>
    private sealed class cancellingBuildStatusFS(IFS inner, Action cancel, string phase) : IFS
    {
        internal int sourceStats;
        internal int sourceReads;
        internal int timestamps;

        public CaseSensitivity CaseSensitivity() => inner.CaseSensitivity();

        public bool FileExists(RootedFilePath path) => inner.FileExists(path);

        public (string contents, bool ok) ReadFile(RootedFilePath path)
        {
            var result = inner.ReadFile(path);
            if (path.AsString().EndsWith(".ts", StringComparison.Ordinal))
            {
                sourceReads++;
                if (phase == "hash")
                {
                    cancel();
                }
            }
            return result;
        }

        public Exception WriteFile(RootedFilePath path, string data) => inner.WriteFile(path, data);

        public Exception AppendFile(RootedFilePath path, string data) => inner.AppendFile(path, data);

        public Exception Remove(RootedPath path) => inner.Remove(path);

        public Exception Chtimes(RootedPath path, DateTime aTime, DateTime mTime)
        {
            timestamps++;
            return inner.Chtimes(path, aTime, mTime);
        }

        public bool DirectoryExists(RootedDirectoryPath path) => inner.DirectoryExists(path);

        public Entries GetAccessibleEntries(RootedDirectoryPath path) => inner.GetAccessibleEntries(path);

        public IFileInfo Stat(RootedPath path)
        {
            var info = inner.Stat(path);
            if (path.AsString().EndsWith(".ts", StringComparison.Ordinal))
            {
                sourceStats++;
                if (phase == "stat")
                {
                    cancel();
                }
            }
            return info;
        }

        public RootedPath Realpath(RootedPath path) => inner.Realpath(path);
    }

    [Theory]
    [InlineData("stat")]
    [InlineData("hash")]
    public void TestBuildStatusStopsOnCancellation(string phase)
    {
        var sys = WatchShallowTests.newSys("", new()
        {
            ["/home/src/workspaces/project/tsconfig.json"] = "{\"compilerOptions\":{\"composite\":true,\"noCheck\":true,\"noLib\":true},\"files\":[\"a.ts\",\"b.ts\",\"globals.d.ts\"]}",
            ["/home/src/workspaces/project/a.ts"] = "export const a = 1;",
            ["/home/src/workspaces/project/b.ts"] = "export const b = 2;",
            ["/home/src/workspaces/project/globals.d.ts"] = TestSys.tscDefaultLibContent,
        });
        string[] args = ["--build", "--singleThreaded", "--verbose", "--extendedDiagnostics"];
        var result = ExecuteUtil.CommandLine(Context.Background, sys, args, sys);
        Assert.Equal(ExitStatus.Success, result.Status);
        foreach (var file in new[] { "/home/src/workspaces/project/a.ts", "/home/src/workspaces/project/b.ts" })
        {
            Assert.Null(sys.FS().Chtimes(TsPathUtil.RootedPathFromNormalized(file), default, sys.Now().AddHours(1)));
        }
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        try
        {
            var fs = new cancellingBuildStatusFS(sys.FS(), cancel, phase);
            var wrapped = new cancellingBuildSystem(sys, fs);
            sys.clearOutput();

            result = ExecuteUtil.CommandLine(ctx, wrapped, args, sys);

            Assert.Equal(ExitStatus.Cancelled, result.Status);
            Assert.Equal(1, fs.sourceStats);
            Assert.Equal(phase == "hash" ? 1 : 0, fs.sourceReads);
            Assert.Equal(0, fs.timestamps);
            Assert.DoesNotContain("Updating output timestamps", sys.currentWrite.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("Total time:", sys.currentWrite.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            cancel();
        }
    }
}
