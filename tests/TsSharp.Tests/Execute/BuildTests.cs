// Ported from TypeScript v7.1.2: tsc/internal/execute/build/graph_test.go, clean_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using TsSharp.Baselines.Tsc;
using TsSharp.Core;
using TsSharp.Execute.Build;
using TsSharp.Execute.Tsc;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Xunit;

namespace TsSharp.Tests.Execute;

/// <summary>An IFS that forwards to another one (Go: embedding vfs.FS in a test struct).</summary>
internal class forwardingFS(IFS inner) : IFS
{
    internal readonly IFS inner = inner;

    public CaseSensitivity CaseSensitivity() => inner.CaseSensitivity();

    public virtual bool FileExists(RootedFilePath path) => inner.FileExists(path);

    public virtual (string contents, bool ok) ReadFile(RootedFilePath path) => inner.ReadFile(path);

    public Exception WriteFile(RootedFilePath path, string data) => inner.WriteFile(path, data);

    public Exception AppendFile(RootedFilePath path, string data) => inner.AppendFile(path, data);

    public virtual Exception Remove(RootedPath path) => inner.Remove(path);

    public Exception Chtimes(RootedPath path, DateTime aTime, DateTime mTime) => inner.Chtimes(path, aTime, mTime);

    public virtual bool DirectoryExists(RootedDirectoryPath path) => inner.DirectoryExists(path);

    public Entries GetAccessibleEntries(RootedDirectoryPath path) => inner.GetAccessibleEntries(path);

    public IFileInfo Stat(RootedPath path) => inner.Stat(path);

    public RootedPath Realpath(RootedPath path) => inner.Realpath(path);
}

/// <summary>A tsc.System over a TestSys with its own FS and output (Go: embedding *tsctests.TestSys).</summary>
internal sealed class wrappedTestSystem : ISystem
{
    internal readonly TestSys TestSys;
    internal IFS fs;
    internal readonly StringBuilder output = new();
    private readonly StringWriter writer;

    internal wrappedTestSystem(TestSys sys)
    {
        TestSys = sys;
        fs = sys.FS();
        writer = new StringWriter(output) { NewLine = "\n" };
    }

    public TextWriter Writer() => writer;

    public TextWriter ErrorWriter() => writer;

    public IFS FS() => fs;

    public RootedDirectoryPath DefaultLibraryPath() => TestSys.DefaultLibraryPath();

    public RootedDirectoryPath GetCurrentDirectory() => TestSys.GetCurrentDirectory();

    public bool WriteOutputIsTTY() => TestSys.WriteOutputIsTTY();

    public int GetWidthOfTerminal() => TestSys.GetWidthOfTerminal();

    public (string value, bool ok) GetEnvironmentVariable(string name) => TestSys.GetEnvironmentVariable(name);

    public DateTime Now() => TestSys.Now();

    public TimeSpan SinceStart() => TestSys.SinceStart();

    public (IGoReadWriteCloser rwc, Exception err) Spawn(string[] command, string dir, IGoWriter stderr) => TestSys.Spawn(command, dir, stderr);
}

public sealed class BuildOrderTests
{
    private static string configName(string project) => "/home/src/workspaces/project/" + project + "/tsconfig.json";

    private static string projectName(string config)
    {
        string str = config;
        if (str.StartsWith("/home/src/workspaces/project/", StringComparison.Ordinal))
        {
            str = str["/home/src/workspaces/project/".Length..];
        }
        if (str.EndsWith("/tsconfig.json", StringComparison.Ordinal))
        {
            str = str[..^"/tsconfig.json".Length];
        }
        return str;
    }

    private static readonly Dictionary<string, string[]> deps = new()
    {
        ["A"] = ["B", "C"],
        ["B"] = ["C", "D"],
        ["C"] = ["D", "E"],
        ["F"] = ["E"],
        ["H"] = ["I"],
        ["I"] = ["J"],
        ["J"] = ["H", "E"],
    };

    public static TheoryData<string, string[], string[], string[], bool> Cases() => new()
    {
        { "specify two roots", ["A", "G"], ["D", "E", "C", "B", "A", "G"], ["D", "E", "G", "C", "B", "A"], false },
        { "multiple parts of the same graph in various orders", ["A"], ["D", "E", "C", "B", "A"], ["D", "E", "C", "B", "A"], false },
        { "multiple parts of the same graph in various orders", ["A", "C", "D"], ["D", "E", "C", "B", "A"], ["D", "E", "C", "B", "A"], false },
        { "multiple parts of the same graph in various orders", ["D", "C", "A"], ["D", "E", "C", "B", "A"], ["D", "E", "C", "B", "A"], false },
        { "other orderings", ["F"], ["E", "F"], ["E", "F"], false },
        { "other orderings", ["E"], ["E"], ["E"], false },
        { "other orderings", ["F", "C", "A"], ["E", "F", "D", "C", "B", "A"], ["E", "D", "F", "C", "B", "A"], false },
        { "returns circular order", ["H"], ["E", "J", "I", "H"], ["E", "J", "I", "H"], true },
        { "returns circular order", ["A", "H"], ["D", "E", "C", "B", "A", "J", "I", "H"], ["D", "E", "C", "J", "B", "I", "A", "H"], true },
    };

    private static void verifyDeps(Orchestrator orchestrator, List<string> buildOrder, bool hasDownStream)
    {
        var reverseDeps = new Dictionary<string, List<string>>();
        foreach (var (project, projectDeps) in deps)
        {
            foreach (var dep in projectDeps)
            {
                if (!reverseDeps.TryGetValue(dep, out var list))
                {
                    reverseDeps[dep] = list = [];
                }
                list.Add(project);
            }
        }
        for (int index = 0; index < buildOrder.Count; index++)
        {
            string project = buildOrder[index];
            var upstream = new List<string>(Array.ConvertAll(orchestrator.Upstream(configName(project)), projectName));
            var expectedUpstream = deps.GetValueOrDefault(project) ?? [];
            Assert.True(upstream.Count <= expectedUpstream.Length, "Expected upstream for " + project + " to be at most " + expectedUpstream.Length + ", got " + upstream.Count);
            foreach (var expected in expectedUpstream)
            {
                bool before = buildOrder.GetRange(0, index).Contains(expected);
                Assert.True(before == upstream.Contains(expected), "Expected upstream for " + project + (before ? " to contain " : " to not contain ") + expected);
            }

            var downstream = new List<string>(Array.ConvertAll(orchestrator.Downstream(configName(project)), projectName));
            var expectedDownstream = hasDownStream ? reverseDeps.GetValueOrDefault(project) ?? [] : [];
            Assert.True(downstream.Count <= expectedDownstream.Count, "Expected downstream for " + project + " to be at most " + expectedDownstream.Count + ", got " + downstream.Count);
            foreach (var expected in expectedDownstream)
            {
                bool after = buildOrder.GetRange(index + 1, buildOrder.Count - index - 1).Contains(expected);
                Assert.True(after == downstream.Contains(expected), "Expected downstream for " + project + (after ? " to contain " : " to not contain ") + expected);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void TestBuildOrderGenerator(string name, string[] projects, string[] expected, string[] expectedSchedule, bool circular)
    {
        _ = name;
        var files = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var project in new[] { "A", "B", "C", "D", "E", "F", "G", "H", "I", "J" })
        {
            files["/home/src/workspaces/project/" + project + "/" + project + ".ts"] = "export {}";
            string referencesStr = "";
            if (deps.TryGetValue(project, out var projectDeps))
            {
                referencesStr = ", \"references\": [" + string.Join(",", Array.ConvertAll(projectDeps, dep => "{ \"path\": \"../" + dep + "\" }")) + "]";
            }
            files[configName(project)] = "{\n                \"compilerOptions\": { \"composite\": true },\n                \"files\": [\"./" + project + ".ts\"],\n                " + referencesStr + "\n            }";
        }

        var sys = TestSys.NewTscSystem(files, CaseSensitivity.CaseSensitive, TsPathUtil.RootedDirectoryPathFromNormalized("/home/src/workspaces/project"));
        var buildCommand = TsOptionsUtil.ParseBuildCommandLine(["--build", "--dry", .. projects], sys.FS(), sys.GetCurrentDirectory());
        var orchestrator = BuildUtil.NewOrchestrator(new Options { Sys = sys, Command = buildCommand });
        orchestrator.GenerateGraph(Context.Background, null);
        var buildOrder = new List<string>(Array.ConvertAll(orchestrator.Order(), config => projectName(config.AsString())));
        Assert.Equal(expected, buildOrder);
        verifyDeps(orchestrator, buildOrder, false);
        var scheduleOrder = new List<string>(Array.ConvertAll(orchestrator.ScheduleOrder(), projectName));
        Assert.Equal(expectedSchedule, scheduleOrder);
        verifyDeps(orchestrator, scheduleOrder, false);

        if (!circular)
        {
            foreach (var (project, projectDeps) in deps)
            {
                int childIndex = buildOrder.IndexOf(project);
                if (childIndex == -1)
                {
                    continue;
                }
                foreach (var dep in projectDeps)
                {
                    int parentIndex = buildOrder.IndexOf(dep);
                    Assert.True(childIndex > parentIndex, "Expecting child " + project + " to be built after parent " + dep);
                }
            }
        }

        orchestrator.GenerateGraphReusingOldTasks(Context.Background);
        var buildOrder2 = new List<string>(Array.ConvertAll(orchestrator.Order(), config => projectName(config.AsString())));
        Assert.Equal(expected, buildOrder2);

        var buildCommandWatch = TsOptionsUtil.ParseBuildCommandLine(["--build", "--watch", .. projects], sys.FS(), sys.GetCurrentDirectory());
        orchestrator = BuildUtil.NewOrchestrator(new Options { Sys = sys, Command = buildCommandWatch });
        orchestrator.GenerateGraph(Context.Background, null);
        var buildOrder3 = new List<string>(Array.ConvertAll(orchestrator.Order(), config => projectName(config.AsString())));
        verifyDeps(orchestrator, buildOrder3, true);
    }

    private sealed class schedulingTestFS(IFS inner) : forwardingFS(inner)
    {
        internal Action<RootedFilePath> onRead;

        public override (string contents, bool ok) ReadFile(RootedFilePath path)
        {
            onRead(path);
            return inner.ReadFile(path);
        }
    }

    private static (wrappedTestSystem sys, schedulingTestFS fs) newSchedulingTestSystem()
    {
        var files = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["/project/lib.d.ts"] = "\ninterface Array<T> {}\ninterface Boolean {}\ninterface CallableFunction {}\ninterface Function {}\ninterface IArguments {}\ninterface NewableFunction {}\ninterface Number {}\ninterface Object {}\ninterface RegExp {}\ninterface String {}\n",
        };
        var schedulingDeps = new Dictionary<string, string[]>
        {
            ["Root"] = ["Middle", "Independent"],
            ["Middle"] = ["Leaf"],
            ["Leaf"] = [],
            ["Independent"] = [],
            ["Other"] = [],
        };
        foreach (var (project, references) in schedulingDeps)
        {
            files["/project/" + project + "/index.ts"] = "export const value = 1;";
            files["/project/" + project + "/tsconfig.json"] = "{\n\t\t\t\"compilerOptions\": { \"composite\": true, \"noLib\": true, \"outDir\": \"dist\" },\n\t\t\t\"files\": [\"../lib.d.ts\", \"index.ts\"],\n\t\t\t\"references\": [" +
                string.Join(",", Array.ConvertAll(references, r => "{ \"path\": \"../" + r + "\" }")) + "]\n\t\t}";
        }
        var testSys = TestSys.NewTscSystem(files, CaseSensitivity.CaseSensitive, TsPathUtil.RootedDirectoryPathFromNormalized("/project"));
        var sys = new wrappedTestSystem(testSys);
        var fs = new schedulingTestFS(sys.fs);
        sys.fs = fs;
        return (sys, fs);
    }

    public static TheoryData<string, string, bool, string[]> SchedulingCases() => new()
    {
        { "full build", "", false, ["Leaf", "Middle", "Independent", "Root", "Other"] },
        { "selected project", "Root", false, ["Leaf", "Middle", "Independent", "Root"] },
        { "selected references", "Root", true, ["Leaf", "Middle", "Independent"] },
    };

    [Theory]
    [MemberData(nameof(SchedulingCases))]
    public void TestBuildScheduling(string name, string project, bool refsOnly, string[] order)
    {
        _ = name;
        var (sys, fs) = newSchedulingTestSystem();
        var independentStarted = new GoDoneChan();
        fs.onRead = path =>
        {
            if (path.BaseName() != "index.ts")
            {
                return;
            }
            switch (path.Directory().BaseName())
            {
                case "Leaf":
                    // Independent must start while Leaf is still occupying a builder.
                    Assert.True(independentStarted.Wait(TimeSpan.FromSeconds(30)), "Independent never started while Leaf was building");
                    break;
                case "Independent":
                    independentStarted.Close();
                    break;
            }
        };
        var command = TsOptionsUtil.ParseBuildCommandLine(["--build", "--verbose", "--builders", "2", "Root", "Other"], sys.FS(), sys.GetCurrentDirectory());
        var orchestrator = BuildUtil.NewOrchestrator(new Options { Sys = sys, Command = command });
        var result = refsOnly ? orchestrator.BuildReferences(Context.Background, project) : orchestrator.Build(Context.Background, project);
        Assert.Equal(ExitStatus.Success, result.Result.Status);
        Assert.Equal(order.Length, result.Statistics.Projects);
        Assert.Equal(order.Length, result.Statistics.ProjectsBuilt);
        var reported = new List<string>();
        foreach (var line in sys.output.ToString().Split('\n'))
        {
            if (line.Contains("Building project", StringComparison.Ordinal))
            {
                foreach (var p in order)
                {
                    if (line.Contains("'" + p + "/tsconfig.json'", StringComparison.Ordinal))
                    {
                        reported.Add(p);
                    }
                }
            }
        }
        Assert.Equal(order, reported);
        foreach (var p in new[] { "Leaf", "Middle", "Independent", "Root", "Other" })
        {
            Assert.Equal(Array.IndexOf(order, p) >= 0, sys.FS().FileExists(sys.GetCurrentDirectory().ResolveFile(p + "/dist/index.js")));
        }
    }
}

public sealed class CleanTests
{
    private static wrappedTestSystem newCleanTestSystem()
    {
        var files = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["/project/a/tsconfig.json"] = "{\n\t\t\t\"compilerOptions\": { \"composite\": true, \"noLib\": true, \"outDir\": \"dist\" },\n\t\t\t\"files\": [\"index.ts\"],\n\t\t\t\"references\": [{ \"path\": \"../b\" }]\n\t\t}",
            ["/project/a/index.ts"] = "export const a = 1;",
            ["/project/a/dist/index.js"] = "export const a = 1;",
            ["/project/a/dist/index.d.ts"] = "export declare const a = 1;",
            ["/project/a/dist/tsconfig.tsbuildinfo"] = "{}",
            ["/project/b/tsconfig.json"] = "{ \"compilerOptions\": { \"composite\": true, \"noLib\": true, \"outDir\": \"dist\" }, \"files\": [\"index.ts\"] }",
            ["/project/b/index.ts"] = "export const b = 1;",
            ["/project/b/dist/index.js"] = "export const b = 1;",
            ["/project/b/dist/index.d.ts"] = "export declare const b = 1;",
            ["/project/b/dist/tsconfig.tsbuildinfo"] = "{}",
            ["/project/c/tsconfig.json"] = "{ \"compilerOptions\": { \"composite\": true, \"noLib\": true, \"outDir\": \"dist\" }, \"files\": [\"index.ts\"] }",
            ["/project/c/index.ts"] = "export const c = 1;",
            ["/project/c/dist/index.js"] = "export const c = 1;",
            ["/project/c/dist/index.d.ts"] = "export declare const c = 1;",
            ["/project/cycle1/tsconfig.json"] = "{\n\t\t\t\"compilerOptions\": { \"composite\": true, \"noLib\": true, \"outDir\": \"dist\" },\n\t\t\t\"files\": [\"index.ts\"],\n\t\t\t\"references\": [{ \"path\": \"../cycle2\" }]\n\t\t}",
            ["/project/cycle1/index.ts"] = "export const cycle1 = 1;",
            ["/project/cycle1/dist/index.js"] = "export const cycle1 = 1;",
            ["/project/cycle2/tsconfig.json"] = "{\n\t\t\t\"compilerOptions\": { \"composite\": true, \"noLib\": true, \"outDir\": \"dist\" },\n\t\t\t\"files\": [\"index.ts\"],\n\t\t\t\"references\": [{ \"path\": \"../cycle1\" }]\n\t\t}",
            ["/project/cycle2/index.ts"] = "export const cycle2 = 1;",
            ["/project/cycle2/dist/index.js"] = "export const cycle2 = 1;",
        };
        return new wrappedTestSystem(TestSys.NewTscSystem(files, CaseSensitivity.CaseSensitive, TsPathUtil.RootedDirectoryPathFromNormalized("/project")));
    }

    private static Orchestrator newCleanTestOrchestrator(ISystem sys, params string[] args)
    {
        var command = TsOptionsUtil.ParseBuildCommandLine(["--build", .. args], sys.FS(), sys.GetCurrentDirectory());
        return BuildUtil.NewOrchestrator(new Options { Sys = sys, Command = command });
    }

    private static bool exists(ISystem sys, string path) => sys.FS().FileExists(TsPathUtil.RootedFilePathFromNormalized(path));

    [Fact]
    public void CleansSelectedProjectAndReferences()
    {
        var sys = newCleanTestSystem();
        var orchestrator = newCleanTestOrchestrator(sys, "a", "c");

        var result = orchestrator.Clean(Context.Background, "a");
        Assert.Equal(ExitStatus.Success, result.Result.Status);
        Assert.Equal(2, result.Statistics.Projects);
        Assert.False(exists(sys, "/project/a/dist/index.js"));
        Assert.False(exists(sys, "/project/b/dist/index.js"));
        Assert.True(exists(sys, "/project/c/dist/index.js"));
    }

    [Fact]
    public void DryRunPreservesOutputs()
    {
        var sys = newCleanTestSystem();
        var orchestrator = newCleanTestOrchestrator(sys, "--dry", "a");

        var result = orchestrator.Clean(Context.Background, "a");
        Assert.Equal(ExitStatus.Success, result.Result.Status);
        Assert.Equal(2, result.Statistics.Projects);
        Assert.True(result.FilesToDelete.Count > 0);
        Assert.True(exists(sys, "/project/a/dist/index.js"));
        Assert.True(exists(sys, "/project/b/dist/index.js"));
    }

    [Fact]
    public void RejectsProjectOutsideBuild()
    {
        var sys = newCleanTestSystem();
        var orchestrator = newCleanTestOrchestrator(sys, "a");

        var result = orchestrator.Clean(Context.Background, "c");
        Assert.Equal(ExitStatus.InvalidProject_OutputsSkipped, result.Result.Status);
        Assert.True(exists(sys, "/project/a/dist/index.js"));
        Assert.True(exists(sys, "/project/b/dist/index.js"));
        Assert.True(exists(sys, "/project/c/dist/index.js"));
    }

    [Fact]
    public void RejectsCircularBuild()
    {
        var sys = newCleanTestSystem();
        var orchestrator = newCleanTestOrchestrator(sys, "cycle1");

        var result = orchestrator.Clean(Context.Background, "cycle1");
        Assert.Equal(ExitStatus.ProjectReferenceCycle_OutputsSkipped, result.Result.Status);
        Assert.True(result.Errors.Count > 0);
        Assert.True(exists(sys, "/project/cycle1/dist/index.js"));
        Assert.True(exists(sys, "/project/cycle2/dist/index.js"));
    }

    private sealed class cancellingCleanFS(IFS inner, Action cancel, bool cancelBeforeRemove) : forwardingFS(inner)
    {
        internal int removals;

        public override bool FileExists(RootedFilePath path)
        {
            bool fileExists = inner.FileExists(path);
            if (fileExists && cancelBeforeRemove && path.AsString().Contains("/dist/", StringComparison.Ordinal))
            {
                cancel();
            }
            return fileExists;
        }

        public override Exception Remove(RootedPath path)
        {
            var err = inner.Remove(path);
            if (err == null)
            {
                removals++;
                cancel();
            }
            return err;
        }
    }

    public static TheoryData<string, string> CancellationCases()
    {
        var data = new TheoryData<string, string>();
        foreach (var entrypoint in new[] { "CLI", "Clean", "CleanReferences" })
        {
            foreach (var phase in new[] { "before clean", "before remove", "after remove" })
            {
                data.Add(entrypoint, phase);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(CancellationCases))]
    public void TestCleanCancellation(string entrypoint, string phase)
    {
        var sys = newCleanTestSystem();
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        try
        {
            var fs = new cancellingCleanFS(sys.FS(), cancel, phase == "before remove");
            sys.fs = fs;
            if (phase == "before clean")
            {
                cancel();
            }
            var orchestrator = newCleanTestOrchestrator(sys, "--clean", "--singleThreaded", "--extendedDiagnostics", "a");

            CommandLineResult result = entrypoint switch
            {
                "CLI" => orchestrator.Start(ctx),
                "Clean" => orchestrator.Clean(ctx, "a").Result,
                _ => orchestrator.CleanReferences(ctx, "a").Result,
            };

            Assert.Equal(ExitStatus.Cancelled, result.Status);
            Assert.Equal(phase == "after remove" ? 1 : 0, fs.removals);
            Assert.DoesNotContain("Total time:", sys.output.ToString(), StringComparison.Ordinal);
            Assert.True(exists(sys, "/project/a/dist/index.js"));
            Assert.True(exists(sys, "/project/a/dist/index.d.ts"));
            Assert.True(exists(sys, "/project/a/dist/tsconfig.tsbuildinfo"));
            Assert.True(exists(sys, "/project/b/dist/tsconfig.tsbuildinfo"));
        }
        finally
        {
            cancel();
        }
    }
}
