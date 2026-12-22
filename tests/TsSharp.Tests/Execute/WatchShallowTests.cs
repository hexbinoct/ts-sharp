// Ported from TypeScript v7.1.2: tsc/internal/execute/tsctests/watch_shallow_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Baselines.Tsc;
using TsSharp.Core;
using TsSharp.Execute;
using TsSharp.Execute.Tsc;
using TsSharp.FsWatch;
using TsSharp.TsPath;
using Xunit;
using Watcher = TsSharp.Execute.Watcher;

namespace TsSharp.Tests.Execute;

public sealed class WatchShallowTests
{
    internal static TestSys newSys(string cwd, Dictionary<string, string> files)
    {
        var input = new TscCase { Cwd = cwd };
        foreach (var (path, content) in files)
        {
            input.Files.Add((path, content, null));
        }
        return TestSys.newTestSys(input, false);
    }

    internal static Watcher startWatch(TestSys sys, params string[] args) =>
        (Watcher)ExecuteUtil.CommandLine(Context.Background, sys, args.Length == 0 ? ["--watch"] : args, sys).Watcher;

    private static RootedFilePath f(string path) => TsPathUtil.RootedFilePathFromNormalized(path);

    private static RootedPath p(string path) => TsPathUtil.RootedPathFromNormalized(path);

    internal static void send(TestSys sys, params (EventKind kind, string path)[] events)
    {
        var list = new List<Event>(events.Length);
        foreach (var (kind, path) in events)
        {
            list.Add(new Event { Kind = kind, Path = path });
        }
        sys.mockWatchBackend.SendEvents(list);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestWatchWildcardFiltersFiles(bool allowJS)
    {
        var sys = newSys("/app", new()
        {
            ["/app/tsconfig.json"] = "{\"compilerOptions\":{\"allowJs\":" + (allowJS ? "true" : "false") + ",\"declaration\":true,\"sourceMap\":true,\"outDir\":\"out\",\"noLib\":true},\"include\":[\"**/*\"]}",
            ["/app/index.ts"] = "export const x = 1;",
        });
        var w = startWatch(sys);
        foreach (var name in new[] { "index.js", "index.d.ts", "index.js.map" })
        {
            Assert.True(sys.fsFromFileMap().FileExists(f("/app/out/" + name)));
        }
        void checkIgnored(string path, EventKind kind)
        {
            int builds = w.FullBuilds() + w.FastPathBuilds();
            sys.clearOutput();
            send(sys, (kind, path));
            w.DoCycle(Context.Background);
            Assert.True(w.FullBuilds() + w.FastPathBuilds() == builds, "unexpected rebuild for " + path + " (" + kind.String() + ")");
            Assert.DoesNotContain("File change detected", sys.getOutput(false), StringComparison.Ordinal);
        }
        foreach (var path in new[] { "/app/build.log", "/app/out/index.js", "/app/out/index.d.ts", "/app/out/index.js.map" })
        {
            sys.writeFileNoError(path, "unrelated");
            checkIgnored(path, EventKind.EventUpdate);
            sys.removeNoError(path);
            checkIgnored(path, EventKind.EventDelete);
        }
        if (!allowJS)
        {
            sys.writeFileNoError("/app/unrelated.js", "const unrelated = 1;");
            checkIgnored("/app/unrelated.js", EventKind.EventUpdate);
        }

        string extension = allowJS ? ".js" : ".ts";
        string added = "/app/new" + extension;
        sys.writeFileNoError(added, "export const added = 2;");
        send(sys, (EventKind.EventUpdate, added));
        w.DoCycle(Context.Background);
        Assert.Contains("added = 2", sys.readFileNoError("/app/out/new.js"), StringComparison.Ordinal);

        sys.writeFileNoError("/app/index.ts", "export const x = 3;");
        send(sys, (EventKind.EventUpdate, "/app/index.ts"));
        w.DoCycle(Context.Background);
        Assert.Contains("x = 3", sys.readFileNoError("/app/out/index.js"), StringComparison.Ordinal);
    }

    [Fact]
    public void TestWatchWildcardDirectoryEvents()
    {
        var sys = newSys("/app", new()
        {
            ["/app/tsconfig.json"] = "{\"compilerOptions\":{\"outDir\":\"out\",\"noLib\":true,\"listFiles\":true},\"include\":[\"**/*\"]}",
            ["/app/index.ts"] = "export const x = 1;",
        });
        var w = startWatch(sys);

        // Deliver only the directory event, as when a populated directory is moved into the project.
        sys.writeFileNoError("/app/generated.log/added.ts", "export const added = 2;");
        send(sys, (EventKind.EventUpdate, "/app/generated.log"));
        w.DoCycle(Context.Background);
        Assert.Contains("added = 2", sys.readFileNoError("/app/out/generated.log/added.js"), StringComparison.Ordinal);
        Assert.Contains("/app/generated.log/added.ts", sys.getOutput(false), StringComparison.Ordinal);

        sys.removeNoError("/app/generated.log/added.ts");
        sys.removeNoError("/app/generated.log");
        int builds = w.FullBuilds();
        sys.clearOutput();
        send(sys, (EventKind.EventDelete, "/app/generated.log"));
        w.DoCycle(Context.Background);
        Assert.Equal(builds + 1, w.FullBuilds());
        Assert.DoesNotContain("/app/generated.log/added.ts", sys.getOutput(false), StringComparison.Ordinal);
    }

    [Fact]
    public void TestWatchWildcardFiltersSameDirectoryOutputs()
    {
        var sys = newSys("/app", new()
        {
            ["/app/tsconfig.json"] = "{\"compilerOptions\":{\"allowJs\":true,\"declaration\":true},\"include\":[\"**/*\"]}",
            ["/app/index.ts"] = "export const value = 1;",
        });
        var w = startWatch(sys);
        foreach (var path in new[] { "/app/index.js", "/app/index.d.ts" })
        {
            Assert.True(sys.fsFromFileMap().FileExists(f(path)));
            foreach (var kind in new[] { EventKind.EventUpdate, EventKind.EventDelete })
            {
                int builds = w.FullBuilds() + w.FastPathBuilds();
                sys.clearOutput();
                if (kind == EventKind.EventDelete)
                {
                    sys.removeNoError(path);
                }
                send(sys, (kind, path));
                w.DoCycle(Context.Background);
                Assert.True(w.FullBuilds() + w.FastPathBuilds() == builds, "unexpected compilation for " + path + " (" + kind.String() + ")");
                Assert.DoesNotContain("File change detected", sys.getOutput(false), StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void TestWatchWildcardUnwrittenDeclarationIsInput()
    {
        var sys = newSys("/app", new()
        {
            ["/app/tsconfig.json"] = "{\n\t\t\t\t\"compilerOptions\":{\"declaration\":true,\"declarationDir\":\"types\",\"rootDir\":\"src\",\"noEmitOnError\":true,\"listFiles\":true},\n\t\t\t\t\"include\":[\"src\",\"types\"],\"exclude\":[]\n\t\t\t}",
            ["/app/src/a.ts"] = "export const value: number = \"error\";",
            ["/app/types/keep.txt"] = "",
        });
        var w = startWatch(sys);
        Assert.Contains("TS2322", sys.getOutput(false), StringComparison.Ordinal);
        Assert.False(sys.fsFromFileMap().FileExists(f("/app/types/a.d.ts")));

        sys.writeFileNoError("/app/types/a.d.ts", "declare const suppliedExternally: true;");
        sys.clearOutput();
        int builds = w.FullBuilds();
        send(sys, (EventKind.EventUpdate, "/app/types/a.d.ts"));
        w.DoCycle(Context.Background);
        Assert.Equal(builds + 1, w.FullBuilds());
        Assert.Contains("/app/types/a.d.ts", sys.getOutput(false), StringComparison.Ordinal);
    }

    [Fact]
    public void TestWatchWildcardTracksFirstFastPathOutputs()
    {
        var sys = newSys("/app", new()
        {
            ["/app/tsconfig.json"] = "{\"compilerOptions\":{\"allowJs\":true,\"declaration\":true,\"noEmitOnError\":true},\"include\":[\"**/*\"]}",
            ["/app/index.ts"] = "export const value: number = \"error\";",
        });
        var w = startWatch(sys);
        Assert.Contains("TS2322", sys.getOutput(false), StringComparison.Ordinal);
        Assert.False(sys.fsFromFileMap().FileExists(f("/app/index.js")));
        Assert.False(sys.fsFromFileMap().FileExists(f("/app/index.d.ts")));

        sys.writeFileNoError("/app/index.ts", "export const value: number = 2;");
        send(sys, (EventKind.EventUpdate, "/app/index.ts"));
        w.DoCycle(Context.Background);
        Assert.Equal(1, w.FastPathBuilds());
        Assert.Contains("value = 2", sys.readFileNoError("/app/index.js"), StringComparison.Ordinal);
        Assert.Contains("value: number", sys.readFileNoError("/app/index.d.ts"), StringComparison.Ordinal);
        foreach (var path in new[] { "/app/index.js", "/app/index.d.ts" })
        {
            sys.clearOutput();
            int builds = w.FullBuilds() + w.FastPathBuilds();
            send(sys, (EventKind.EventUpdate, path));
            w.DoCycle(Context.Background);
            Assert.Equal(builds, w.FullBuilds() + w.FastPathBuilds());
            Assert.DoesNotContain("File change detected", sys.getOutput(false), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TestWatchWildcardRetiresRemovedSourceOutputs()
    {
        var sys = newSys("/app", new()
        {
            ["/app/tsconfig.json"] = "{\"compilerOptions\":{\"composite\":true,\"emitDeclarationOnly\":true,\"listFiles\":true},\"include\":[\"**/*\"]}",
            ["/app/a.ts"] = "export const a = 1;",
            ["/app/b.ts"] = "export const b = 2;",
        });
        var w = startWatch(sys);
        Assert.True(sys.fsFromFileMap().FileExists(f("/app/a.d.ts")));
        var bModTime = sys.FS().Stat(p("/app/b.d.ts")).ModTime;

        sys.removeNoError("/app/a.ts");
        sys.removeNoError("/app/a.d.ts");
        sys.clearOutput();
        send(sys, (EventKind.EventDelete, "/app/a.ts"), (EventKind.EventDelete, "/app/a.d.ts"));
        w.DoCycle(Context.Background);
        Assert.DoesNotContain("/app/a.ts", sys.getOutput(false), StringComparison.Ordinal);
        Assert.Equal(bModTime, sys.FS().Stat(p("/app/b.d.ts")).ModTime);

        sys.clearOutput();
        int builds = w.FullBuilds() + w.FastPathBuilds();
        send(sys, (EventKind.EventUpdate, "/app/b.d.ts"));
        w.DoCycle(Context.Background);
        Assert.Equal(builds, w.FullBuilds() + w.FastPathBuilds());
        Assert.DoesNotContain("File change detected", sys.getOutput(false), StringComparison.Ordinal);

        sys.writeFileNoError("/app/a.d.ts", "declare const suppliedExternally: true;");
        sys.clearOutput();
        builds = w.FullBuilds();
        send(sys, (EventKind.EventUpdate, "/app/a.d.ts"));
        w.DoCycle(Context.Background);
        Assert.Equal(builds + 1, w.FullBuilds());
        Assert.Contains("/app/a.d.ts", sys.getOutput(false), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"declarationDir\":\"next\"")]
    [InlineData("\"declarationDir\":\"types\",\"noEmit\":true")]
    public void TestWatchWildcardRetiresReconfiguredOutputs(string options)
    {
        static string config(string options) =>
            "{\"compilerOptions\":{\"declaration\":true,\"emitDeclarationOnly\":true,\"rootDir\":\"src\",\"listFiles\":true," + options + "},\"include\":[\"src\",\"types\"],\"exclude\":[]}";
        var sys = newSys("/app", new()
        {
            ["/app/tsconfig.json"] = config("\"declarationDir\":\"types\""),
            ["/app/src/a.ts"] = "export const a = 1;",
        });
        var w = startWatch(sys);
        Assert.True(sys.fsFromFileMap().FileExists(f("/app/types/a.d.ts")));

        sys.removeNoError("/app/types/a.d.ts");
        sys.writeFileNoError("/app/tsconfig.json", config(options));
        send(sys, (EventKind.EventUpdate, "/app/tsconfig.json"));
        w.DoCycle(Context.Background);

        sys.writeFileNoError("/app/types/a.d.ts", "declare const suppliedExternally: true;");
        sys.clearOutput();
        int builds = w.FullBuilds();
        send(sys, (EventKind.EventUpdate, "/app/types/a.d.ts"));
        w.DoCycle(Context.Background);
        Assert.Equal(builds + 1, w.FullBuilds());
        Assert.Contains("/app/types/a.d.ts", sys.getOutput(false), StringComparison.Ordinal);
    }

    [Fact]
    public void TestWatchReplacedDirectoryMixedUpdate()
    {
        var sys = newSys("/app", new()
        {
            ["/app/tsconfig.json"] = "{\"compilerOptions\":{\"outDir\":\"out\"},\"include\":[\"**/*\"]}",
            ["/app/main.ts"] = "import { value } from \"./lib/value\"; export const main = value;",
            ["/app/lib/value.ts"] = "export const value = 1;",
        });
        var w = startWatch(sys);
        var modTime = sys.FS().Stat(p("/app/lib/value.ts")).ModTime;
        sys.removeNoError("/app/lib/value.ts");
        sys.removeNoError("/app/lib");
        sys.writeFileNoError("/app/lib/value.ts", "export const value = 2;");
        Assert.Null(sys.FS().Chtimes(p("/app/lib/value.ts"), modTime, modTime));
        sys.writeFileNoError("/app/main.ts", "import { value } from \"./lib/value\"; export const updated = value;");
        int builds = w.FullBuilds();
        send(sys, (EventKind.EventUpdate, "/app/lib"), (EventKind.EventUpdate, "/app/main.ts"));
        w.DoCycle(Context.Background);
        Assert.Contains("value = 2", sys.readFileNoError("/app/out/lib/value.js"), StringComparison.Ordinal);
        Assert.Equal(builds + 1, w.FullBuilds());
    }

    public static TheoryData<string, string, bool> DirectoryReplacedByFileCases()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var directory in new[] { "lib", "lib.ts" })
        {
            foreach (var roots in new[] { "wildcard", "explicit" })
            {
                foreach (var mixed in new[] { false, true })
                {
                    data.Add(directory, roots, mixed);
                }
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(DirectoryReplacedByFileCases))]
    public void TestWatchDirectoryReplacedByFile(string directory, string roots, bool mixed)
    {
        string rootsConfig = roots == "wildcard" ? "\"include\":[\"**/*\"]" : "\"files\":[\"main.ts\"]";
        string source = "/app/" + directory + "/nested/value.ts";
        string main = "import { value } from \"./" + directory + "/nested/value\"; export const main = value;";
        var sys = newSys("/app", new()
        {
            ["/app/tsconfig.json"] = "{\"compilerOptions\":{\"outDir\":\"out\",\"listFiles\":true}," + rootsConfig + "}",
            ["/app/main.ts"] = main,
            [source] = "export const value = 1;",
            ["/app/" + directory + "/nested/package.json"] = "{\"type\":\"commonjs\"}",
        });
        var w = startWatch(sys);
        Assert.Contains(source, sys.getOutput(false), StringComparison.Ordinal);
        Assert.Contains("Found 0 errors", sys.getOutput(false), StringComparison.Ordinal);

        sys.removeNoError(source);
        sys.removeNoError("/app/" + directory + "/nested/package.json");
        sys.removeNoError("/app/" + directory + "/nested");
        sys.removeNoError("/app/" + directory);
        sys.writeFileNoError("/app/" + directory, "export const replacement = 2;");
        var events = new List<(EventKind, string)> { (EventKind.EventUpdate, "/app/" + directory) };
        if (mixed)
        {
            sys.writeFileNoError("/app/main.ts", main + "\nexport const updated = true;");
            events.Add((EventKind.EventUpdate, "/app/main.ts"));
        }
        sys.clearOutput();
        send(sys, [.. events]);
        w.DoCycle(Context.Background);
        Assert.Contains("TS2307", sys.getOutput(false), StringComparison.Ordinal);
        Assert.DoesNotContain(source, sys.getOutput(false), StringComparison.Ordinal);
        if (directory == "lib.ts" && roots == "wildcard")
        {
            Assert.Contains("/app/lib.ts\n", sys.getOutput(false), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("build")]
    [InlineData("build/**")]
    [InlineData("build/**/*")]
    public void TestWatchExcludedBuildDirectoryEvents(string exclude)
    {
        var sys = newSys("/app", new()
        {
            ["/app/tsconfig.json"] = "{\n\t\t\t\t\"compilerOptions\":{\"incremental\":true,\"outDir\":\"out\",\"tsBuildInfoFile\":\"./build/tsconfig.tsbuildinfo\"},\n\t\t\t\t\"include\":[\"**/*\"],\"exclude\":[\"" + exclude + "\",\"out\"]\n\t\t\t}",
            ["/app/main.ts"] = "export const main = 1;",
        });
        var w = startWatch(sys);
        Assert.True(sys.fsFromFileMap().FileExists(f("/app/build/tsconfig.tsbuildinfo")));
        sys.clearOutput();
        int builds = w.FullBuilds() + w.FastPathBuilds();
        send(sys, (EventKind.EventUpdate, "/app/build"), (EventKind.EventUpdate, "/app/build/tsconfig.tsbuildinfo"));
        w.DoCycle(Context.Background);
        Assert.Equal(builds, w.FullBuilds() + w.FastPathBuilds());
        Assert.DoesNotContain("File change detected", sys.getOutput(false), StringComparison.Ordinal);

        sys.writeFileNoError("/app/build-other/new.ts", "export const added = 2;");
        send(sys, (EventKind.EventUpdate, "/app/build-other"));
        w.DoCycle(Context.Background);
        Assert.Contains("added = 2", sys.readFileNoError("/app/out/build-other/new.js"), StringComparison.Ordinal);
    }

    [Fact]
    public void TestWatchExcludedDirectoryKeepsImportedDependencies()
    {
        var sys = newSys("/app", new()
        {
            ["/app/tsconfig.json"] = "{\n\t\t\t\t\"compilerOptions\":{\"incremental\":true,\"outDir\":\"out\",\"tsBuildInfoFile\":\"./build/tsconfig.tsbuildinfo\"},\n\t\t\t\t\"include\":[\"**/*\"],\"exclude\":[\"build\",\"out\"]\n\t\t\t}",
            ["/app/main.ts"] = "export { value } from \"./build/dependency\";",
            ["/app/build/dependency.ts"] = "export const value = 1;",
        });
        var w = startWatch(sys);
        sys.writeFileNoError("/app/build/dependency.ts", "export const value = 2;");
        send(sys, (EventKind.EventUpdate, "/app/build"), (EventKind.EventUpdate, "/app/build/tsconfig.tsbuildinfo"));
        w.DoCycle(Context.Background);
        Assert.Contains("value = 2", sys.readFileNoError("/app/out/build/dependency.js"), StringComparison.Ordinal);
    }

    [Fact]
    public void TestWatchRestoredDeclarationOutputEvents()
    {
        var sys = newSys("/app", new()
        {
            ["/app/tsconfig.json"] = "{\"compilerOptions\":{\"composite\":true,\"emitDeclarationOnly\":true}}",
            ["/app/main.ts"] = "export const main = 1;",
        });
        var prebuild = ExecuteUtil.CommandLine(Context.Background, sys, null, sys);
        Assert.Equal(0, (int)prebuild.Status);
        var modTime = sys.FS().Stat(p("/app/main.d.ts")).ModTime;
        Assert.True(sys.fsFromFileMap().FileExists(f("/app/tsconfig.tsbuildinfo")));
        var w = startWatch(sys);
        Assert.Equal(modTime, sys.FS().Stat(p("/app/main.d.ts")).ModTime);

        sys.clearOutput();
        int builds = w.FullBuilds() + w.FastPathBuilds();
        send(sys, (EventKind.EventUpdate, "/app/main.d.ts"));
        w.DoCycle(Context.Background);
        Assert.Equal(builds, w.FullBuilds() + w.FastPathBuilds());
        Assert.DoesNotContain("File change detected", sys.getOutput(false), StringComparison.Ordinal);
    }

    [Fact]
    public void TestWatchRestoredUnwrittenDeclarationIsInput()
    {
        var sys = newSys("/app", new()
        {
            ["/app/tsconfig.json"] = "{\n\t\t\t\t\"compilerOptions\":{\"composite\":true,\"noEmitOnError\":true,\"rootDir\":\"src\",\"declarationDir\":\"types\",\"listFiles\":true},\n\t\t\t\t\"include\":[\"src\",\"types\"],\"exclude\":[]\n\t\t\t}",
            ["/app/src/a.ts"] = "export const value: number = \"error\";",
            ["/app/types/keep.txt"] = "",
        });
        var prebuild = ExecuteUtil.CommandLine(Context.Background, sys, null, sys);
        Assert.Equal(1, (int)prebuild.Status);
        Assert.True(sys.fsFromFileMap().FileExists(f("/app/tsconfig.tsbuildinfo")));
        Assert.False(sys.fsFromFileMap().FileExists(f("/app/types/a.d.ts")));
        var w = startWatch(sys);

        sys.writeFileNoError("/app/types/a.d.ts", "declare const suppliedExternally: true;");
        sys.clearOutput();
        int builds = w.FullBuilds();
        send(sys, (EventKind.EventUpdate, "/app/types/a.d.ts"));
        w.DoCycle(Context.Background);
        Assert.Equal(builds + 1, w.FullBuilds());
        Assert.Contains("/app/types/a.d.ts", sys.getOutput(false), StringComparison.Ordinal);
    }

    /// <summary>
    /// shallowProjectFiles is a project close to the filesystem root (a common Docker WORKDIR) that imports a file from a
    /// sibling directory which is not part of "include", plus a bare import whose failed lookups walk up to /node_modules.
    /// </summary>
    private static Dictionary<string, string> shallowProjectFiles(string compilerOptions) => new()
    {
        ["/app/tsconfig.json"] = "{\"compilerOptions\":{" + compilerOptions + "\"rootDir\":\"..\",\"outDir\":\"out\",\"noLib\":true},\"include\":[\"*.ts\"]}",
        ["/app/index.ts"] = "import { s } from \"../shared/s\";\n// @ts-ignore\nimport \"missing-package\";\nexport const x = s;",
        ["/shared/s.ts"] = "export const s = 1;",
    };

    /// <summary>isWatched reports whether dir has an open watch. The mock keeps closed watches in Dirs, so a nil check is not enough.</summary>
    internal static bool isWatched(TestSys sys, string dir) =>
        sys.mockWatchBackend.Dirs.TryGetValue(TsPathUtil.RootedDirectoryPathFromNormalized(dir), out var w) && w != null && !w.Closed;

    private static void assertShallowProjectWatches(TestSys sys)
    {
        Assert.True(isWatched(sys, "/app"), "the tsconfig directory /app must be watched");
        Assert.True(isWatched(sys, "/shared"), "the directory of the imported program file /shared/s.ts must be watched");
        // Failed lookups of "missing-package" reach /node_modules. They must not turn into a watch on /.
        Assert.False(isWatched(sys, "/"), "/ must never be watched");
    }

    private static void editShallowProjectFiles(TestSys sys, IWatcher w)
    {
        var fs = sys.fsFromFileMap();

        sys.writeFileNoError("/shared/s.ts", "export const s = 2;");
        send(sys, (EventKind.EventUpdate, "/shared/s.ts"));
        w.DoCycle(Context.Background);
        var (outText, _) = fs.ReadFile(f("/app/out/shared/s.js"));
        Assert.Contains("s = 2", outText ?? "", StringComparison.Ordinal);

        sys.writeFileNoError("/app/index.ts", "import { s } from \"../shared/s\"; export const y = s;");
        send(sys, (EventKind.EventUpdate, "/app/index.ts"));
        w.DoCycle(Context.Background);
        (outText, _) = fs.ReadFile(f("/app/out/app/index.js"));
        Assert.Contains("y = ", outText ?? "", StringComparison.Ordinal);
    }

    /// <summary>
    /// TestWatchShallowProjectWithImportedFile verifies that tsc --watch rebuilds a project that lives close to the
    /// filesystem root, both for its own files and for a file it imports from outside "include".
    /// </summary>
    [Fact]
    public void TestWatchShallowProjectWithImportedFile()
    {
        var sys = newSys("/app", shallowProjectFiles(""));
        var result = ExecuteUtil.CommandLine(Context.Background, sys, ["--watch"], sys);
        Assert.NotNull(result.Watcher);

        assertShallowProjectWatches(sys);
        editShallowProjectFiles(sys, result.Watcher);
    }

    /// <summary>TestBuildWatchShallowProjectWithImportedFile is the tsc -b --watch variant of TestWatchShallowProjectWithImportedFile.</summary>
    [Fact]
    public void TestBuildWatchShallowProjectWithImportedFile()
    {
        var sys = newSys("/app", shallowProjectFiles("\"composite\":true,"));
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        try
        {
            var result = ExecuteUtil.CommandLine(ctx, sys, ["--build", "--watch"], sys);
            Assert.NotNull(result.Watcher);

            assertShallowProjectWatches(sys);
            editShallowProjectFiles(sys, result.Watcher);
        }
        finally
        {
            cancel();
        }
    }

    /// <summary>shallowRootFileProjectFiles is a project in /app whose "files" list a root file in the sibling directory /shared.</summary>
    private static Dictionary<string, string> shallowRootFileProjectFiles(string compilerOptions) => new()
    {
        ["/app/tsconfig.json"] = "{\"compilerOptions\":{" + compilerOptions + "\"rootDir\":\"..\",\"outDir\":\"out\",\"noLib\":true},\"files\":[\"index.ts\",\"../shared/root.ts\"]}",
        ["/app/index.ts"] = "export const x = 1;",
        ["/shared/root.ts"] = "export const r = 1;",
    };

    /// <summary>
    /// deleteAndRecreateShallowRootFile deletes /shared/root.ts and writes it back. While the file is missing it is not
    /// part of the program, but it is still a root file, so /shared must stay watched for the rebuild on recreation.
    /// </summary>
    private static void deleteAndRecreateShallowRootFile(TestSys sys, IWatcher w)
    {
        var fs = sys.fsFromFileMap();
        Assert.True(isWatched(sys, "/shared"), "the directory of the root file /shared/root.ts must be watched");

        sys.removeNoError("/shared/root.ts");
        send(sys, (EventKind.EventDelete, "/shared/root.ts"));
        w.DoCycle(Context.Background);
        Assert.True(isWatched(sys, "/shared"), "/shared must stay watched while the root file /shared/root.ts is missing");
        Assert.False(isWatched(sys, "/"), "/ must never be watched");

        sys.writeFileNoError("/shared/root.ts", "export const r = 2;");
        send(sys, (EventKind.EventUpdate, "/shared/root.ts"));
        w.DoCycle(Context.Background);
        var (outText, _) = fs.ReadFile(f("/app/out/shared/root.js"));
        Assert.Contains("r = 2", outText ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void TestWatchShallowProjectRecreatedRootFile()
    {
        var sys = newSys("/app", shallowRootFileProjectFiles(""));
        var result = ExecuteUtil.CommandLine(Context.Background, sys, ["--watch"], sys);
        Assert.NotNull(result.Watcher);

        deleteAndRecreateShallowRootFile(sys, result.Watcher);
    }

    [Fact]
    public void TestBuildWatchShallowProjectRecreatedRootFile()
    {
        var sys = newSys("/app", shallowRootFileProjectFiles("\"composite\":true,"));
        var (ctx, cancel) = Context.WithCancel(Context.Background);
        try
        {
            var result = ExecuteUtil.CommandLine(ctx, sys, ["--build", "--watch"], sys);
            Assert.NotNull(result.Watcher);

            deleteAndRecreateShallowRootFile(sys, result.Watcher);
        }
        finally
        {
            cancel();
        }
    }
}
