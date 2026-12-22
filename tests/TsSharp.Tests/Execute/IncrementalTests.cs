// Ported from TypeScript v7.1.2: tsc/internal/execute/incremental/buildinfo_path_test.go (all of it: JSON round trips,
//   deletion handling), external_diagnostic_test.go, programtosnapshot_test.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Execute.Incremental;
using TsSharp.Json;
using TsSharp.Localization;
using TsSharp.Parsing;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs.VfsTest;
using Xunit;
using IncrementalProgram = TsSharp.Execute.Incremental.Program;

namespace TsSharp.Tests.Execute;

public sealed class IncrementalTests
{
    private static PathKey P(string s) => TsPathUtil.CaseSensitive.PathKey(TsPathUtil.RootedPathFromNormalized(s));

    private static RootedDirectoryPath D(string s) => TsPathUtil.RootedDirectoryPathFromNormalized(s);

    [Fact]
    public void TestBuildInfoPathJSONRoundTrip()
    {
        var buildInfo = new BuildInfo
        {
            Root = [new BuildInfoRoot { NonIncremental = "./src/root.ts" }],
            PackageJsons = ["./package.json"],
            MissingPackageJsons = ["../package.json"],
            FileNames = ["./src/root.ts", "lib.es5.d.ts"],
            LatestChangedDtsFile = "./dist/root.d.ts",
        };

        var (data, err) = JsonUtil.Marshal(buildInfo);
        Assert.Null(err);
        Assert.Equal(
            """{"root":["./src/root.ts"],"packageJsons":["./package.json"],"missingPackageJsons":["../package.json"],"fileNames":["./src/root.ts","lib.es5.d.ts"],"latestChangedDtsFile":"./dist/root.d.ts"}""",
            data);

        var roundTripped = new BuildInfo();
        Assert.Null(JsonUtil.Unmarshal(data, roundTripped));
        Assert.Single(roundTripped.Root);
        Assert.Equal("./src/root.ts", roundTripped.Root[0].NonIncremental);
        Assert.Equal(buildInfo.PackageJsons, roundTripped.PackageJsons);
        Assert.Equal(buildInfo.MissingPackageJsons, roundTripped.MissingPackageJsons);
        Assert.Equal(buildInfo.FileNames, roundTripped.FileNames);
        Assert.Equal(buildInfo.LatestChangedDtsFile, roundTripped.LatestChangedDtsFile);
    }

    [Fact]
    public void TestBuildInfoCompilerOptionsJSONRoundTrip()
    {
        const string input = """{"options":{"paths":{"second":["b","a"],"first":[]},"rootDirs":["./src","../generated"],"typeRoots":["./types"],"types":[],"customConditions":["custom"],"pathsBasePath":"../configs/first"}}""";
        var info = new BuildInfo();
        Assert.Null(JsonUtil.Unmarshal(input, info));
        var options = info.GetCompilerOptions(D("/project/dist"));
        Assert.Equal(["second", "first"], [.. options.Paths.Keys()]);
        Assert.Equal(["b", "a"], options.Paths.GetOrZero("second"));
        Assert.Empty(options.Paths.GetOrZero("first"));
        Assert.NotNull(options.Types);
        Assert.Equal("/project/dist/src", options.RootDirs[0].AsString());
        Assert.Equal("/project/generated", options.RootDirs[1].AsString());
        Assert.Equal("/project/dist/types", options.TypeRoots[0].AsString());
        Assert.Equal("/project/configs/first", options.PathsBasePath.AsString());
        Assert.Equal("", info.GetCompilerOptions(default).PathsBasePath.AsString());
        var (data, err) = JsonUtil.Marshal(info);
        Assert.Null(err);
        Assert.Equal(input, data);
        var restored = new BuildInfo();
        Assert.Null(JsonUtil.Unmarshal(data, restored));
        var restoredOptions = restored.GetCompilerOptions(D("/project/dist"));
        Assert.False(TsOptionsUtil.CompilerOptionsAffectEmit(options, restoredOptions));
        Assert.False(TsOptionsUtil.CompilerOptionsAffectSemanticDiagnostics(options, restoredOptions));
    }

    [Theory]
    [InlineData("1", 1, 0, "")]
    [InlineData("[2,5]", 2, 5, "")]
    [InlineData("\"./a.ts\"", 0, 0, "./a.ts")]
    public void TestBuildInfoRootJSONRoundTrip(string json, int start, int end, string nonIncremental)
    {
        var root = new BuildInfoRoot();
        Assert.Null(JsonUtil.Unmarshal(json, root));
        Assert.Equal(start, root.Start);
        Assert.Equal(end, root.End);
        Assert.Equal(nonIncremental, root.NonIncremental);
        Assert.Equal(json, JsonUtil.Marshal(root).output);
    }

    [Theory]
    [InlineData("3")]
    [InlineData("[3]")]
    [InlineData("[3,1]")]
    public void TestBuildInfoFilePendingEmitJSONRoundTrip(string json)
    {
        var pending = new BuildInfoFilePendingEmit();
        Assert.Null(JsonUtil.Unmarshal(json, pending));
        Assert.Equal(3, pending.FileId);
        Assert.Equal(json, JsonUtil.Marshal(pending).output);
    }

    [Theory]
    [InlineData("4")]
    [InlineData("[4,\"sig\"]")]
    [InlineData("[4,[]]")]
    [InlineData("[4,[\"sig\"]]")]
    public void TestBuildInfoEmitSignatureJSONRoundTrip(string json)
    {
        var signature = new BuildInfoEmitSignature();
        Assert.Null(JsonUtil.Unmarshal(json, signature));
        Assert.Equal(4, signature.FileId);
        Assert.Equal(json, JsonUtil.Marshal(signature).output);
    }

    [Theory]
    [InlineData("\"v\"")]
    [InlineData("{\"version\":\"v\",\"noSignature\":true}")]
    [InlineData("{\"version\":\"v\",\"signature\":\"s\",\"affectsGlobalScope\":true,\"impliedNodeFormat\":99}")]
    public void TestBuildInfoFileInfoJSONRoundTrip(string json)
    {
        var info = new BuildInfoFileInfo();
        Assert.Null(JsonUtil.Unmarshal(json, info));
        Assert.Equal(json, JsonUtil.Marshal(info).output);
    }

    [Fact]
    public void TestExternalDiagnosticBuildInfoRoundTrip()
    {
        var file = ParserUtil.ParseSourceFile(new SourceFileParseOptions
        {
            FileName = TsPathUtil.RootedFilePathFromNormalized("/app.vue"),
            PathKey = P("/app.vue"),
        }, "", ScriptKind.TS);
        var diagnostic = AstUtil.NewExternalDiagnostic(file, CoreUtil.NewTextRange(1, 2), "vue", Category.Warning, 1001, "mapper warning");

        var serialized = IncrementalUtil.astDiagToBuildInfoDiag(diagnostic, file);
        Assert.Equal("vue", serialized.source);
        Assert.Equal("mapper warning", serialized.messageText);

        var restored = serialized.toDiagnostic(null, file);
        Assert.Equal("vue", restored.Source());
        Assert.Equal("mapper warning", restored.Localize(Locale.Default));
    }

    private const string deletionTestLib = """
        interface Array<T> {}
        interface Boolean {}
        interface CallableFunction {}
        interface Function {}
        interface IArguments {}
        interface NewableFunction {}
        interface Number {}
        interface Object {}
        interface RegExp {}
        interface String {}

        """;

    private static IncrementalProgram newDeletionTestProgram(Dictionary<string, object> files, string[] roots, CompilerOptions options, IncrementalProgram old)
    {
        files = new Dictionary<string, object>(files)
        {
            ["/lib/" + TsOptionsUtil.GetDefaultLibFileName(options)] = files["/lib/lib.d.ts"],
        };
        var host = CompilerUtil.NewCompilerHost(VfsTestUtil.FromMap(files, TsPathUtil.CaseSensitive), D("/lib"), null, null, null);
        var paths = Array.ConvertAll(roots, name => TsPathUtil.ToRootedFilePath(name, D("/project")));
        var config = TsOptionsUtil.NewParsedCommandLine(options, paths, null, D("/project"), TsPathUtil.CaseSensitive);
        var (program, err) = CompilerUtil.NewProgram(Context.Background, new ProgramOptions { Config = config, Host = host });
        Assert.Null(err);
        return IncrementalUtil.NewProgram(program, old, IncrementalUtil.CreateHost(host), null, false);
    }

    public static TheoryData<Tristate, string> GlobalDeletionCases()
    {
        var data = new TheoryData<Tristate, string>();
        foreach (var single in new[] { Tristate.TSFalse, Tristate.TSTrue })
        {
            foreach (var kind in new[] { "new error", "cleared error", "scope loss" })
            {
                data.Add(single, kind);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(GlobalDeletionCases))]
    public void TestGlobalDeletionInvalidatesRetainedLibraryDiagnostics(Tristate single, string kind)
    {
        var options = new CompilerOptions
        {
            Incremental = Tristate.TSTrue,
            NoEmit = Tristate.TSTrue,
            SingleThreaded = single,
            TsBuildInfoFile = TsPathUtil.RootedFilePathFromNormalized("/project/state.tsbuildinfo"),
        };
        string library = deletionTestLib + "interface LibraryConsumer { property: RemovedGlobal; }";
        string global = "interface RemovedGlobal { x: string; }";
        if (kind == "cleared error")
        {
            library = deletionTestLib + "interface Shared<T> {}";
            global = "interface Shared<T, U> {}";
        }
        var files = new Dictionary<string, object>
        {
            ["/lib/lib.d.ts"] = library,
            ["/project/global.d.ts"] = global,
            ["/project/consumer.ts"] = "export const unchanged = 1;",
            ["/project/module.d.ts"] = "export interface Unrelated {}",
        };
        var old = newDeletionTestProgram(files, ["global.d.ts", "consumer.ts", "module.d.ts"], options, null);
        old.GetSemanticDiagnostics(Context.Background, null);
        old.Emit(Context.Background, default);
        var roots = new List<string> { "consumer.ts" };
        if (kind == "scope loss")
        {
            files["/project/global.d.ts"] = "export " + global;
            roots.Add("global.d.ts");
        }
        else
        {
            files.Remove("/project/global.d.ts");
        }
        files.Remove("/project/module.d.ts");
        var current = newDeletionTestProgram(files, [.. roots], options, old);
        var cold = newDeletionTestProgram(files, [.. roots], options, null);
        var actual = current.GetSemanticDiagnostics(Context.Background, null) ?? [];
        var expected = cold.GetSemanticDiagnostics(Context.Background, null) ?? [];
        if (kind == "cleared error")
        {
            Assert.Empty(expected);
        }
        else
        {
            Assert.Single(expected);
            Assert.Equal(2304, expected[0].Code());
        }
        Assert.Equal(expected.Length, actual.Length);
        if (actual.Length != 0)
        {
            Assert.Equal(expected[0].Code(), actual[0].Code());
        }
    }

    public static TheoryData<int, string> EmptyProgramDeletionCases()
    {
        var data = new TheoryData<int, string>();
        for (int flags = 0; flags < 8; flags++)
        {
            foreach (var roots in new[] { "global.d.ts", "module.d.ts", "global.d.ts,module.d.ts" })
            {
                data.Add(flags, roots);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(EmptyProgramDeletionCases))]
    public void TestEmptyProgramDeletionEmitsBuildInfo(int flags, string rootList)
    {
        var options = new CompilerOptions
        {
            Incremental = Tristate.TSTrue,
            TsBuildInfoFile = TsPathUtil.RootedFilePathFromNormalized("/project/state.tsbuildinfo"),
            NoCheck = (flags & 1) != 0 ? Tristate.TSTrue : Tristate.TSFalse,
            NoEmit = (flags & 2) != 0 ? Tristate.TSTrue : Tristate.TSFalse,
            Composite = (flags & 4) != 0 ? Tristate.TSTrue : Tristate.TSFalse,
        };
        var files = new Dictionary<string, object>
        {
            ["/lib/lib.d.ts"] = deletionTestLib,
            ["/project/global.d.ts"] = "interface RemovedGlobal {}",
            ["/project/module.d.ts"] = "export interface Unrelated {}",
        };
        var old = newDeletionTestProgram(files, rootList.Split(','), options, null);
        old.GetSemanticDiagnostics(Context.Background, null);
        old.Emit(Context.Background, default);
        Assert.False(old.snapshot.buildInfoEmitPendingLoad(), "initial build info was not emitted");
        files.Remove("/project/global.d.ts");
        files.Remove("/project/module.d.ts");
        var current = newDeletionTestProgram(files, [], options, old);
        Assert.Empty(current.GetSourceFiles());
        int writes = 0;
        current.Emit(Context.Background, new EmitOptions
        {
            WriteFile = (name, text, _) =>
            {
                if (name.ExtensionIs(TsPathUtil.ExtensionTsBuildInfo))
                {
                    writes++;
                    var info = new BuildInfo();
                    Assert.Null(JsonUtil.Unmarshal(text, info));
                    Assert.True((info.FileNames?.Count ?? 0) == 0 && (info.FileInfos?.Length ?? 0) == 0 && (info.ChangeFileSet?.Length ?? 0) == 0 && (info.AffectedFilesPendingEmit?.Count ?? 0) == 0,
                        "empty program persisted removed state: " + text);
                }
                return null;
            },
        });
        Assert.Equal(1, writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestGlobalFileDeletionAfterNonGlobalFile(bool globalFirst)
    {
        var program = newDeletionTestProgram(new()
        {
            ["/lib/lib.d.ts"] = deletionTestLib,
            ["/project/consumer.ts"] = "export {};",
        }, ["consumer.ts"], new CompilerOptions { Incremental = Tristate.TSTrue, NoEmit = Tristate.TSTrue }, null);
        var current = program.snapshot;
        var to = new toProgramSnapshot { program = program.program, snapshot = current };
        var deletions = new List<(PathKey path, FileInfo info)>
        {
            (P("/empty.d.ts"), new FileInfo()),
            (P("/globals.d.ts"), new FileInfo { affectsGlobalScope = true }),
        };
        if (globalFirst)
        {
            deletions.Reverse();
        }
        // Enumerate both possible orders without relying on SyncMap iteration order.
        IncrementalUtil.forEachDeletedFile(callback =>
        {
            foreach (var (path, info) in deletions)
            {
                if (!callback(path, info))
                {
                    return;
                }
            }
        }, current.fileInfos, to.handleDeletedFile);
        Assert.True(to.globalFileRemoved);
        to.invalidateGlobalScope();
        Assert.True(current.changedFilesSet.Has(P("/project/consumer.ts")));
        Assert.True(current.buildInfoEmitPendingLoad());
    }

    [Theory]
    [InlineData("unchanged", "/a,/module,/b", "/a,/module,/b", false)]
    [InlineData("global reorder", "/a,/module,/b", "/b,/module,/a", true)]
    [InlineData("module reorder", "/a,/module,/b", "/module,/a,/b", false)]
    [InlineData("global added", "/a,/b", "/a,/new,/b", false)]
    [InlineData("global removed", "/a,/removed,/b", "/a,/b", false)]
    [InlineData("reorder with removal", "/a,/removed,/b", "/b,/a", true)]
    public void TestGlobalFileOrderChanged(string name, string oldOrder, string newOrder, bool changed)
    {
        _ = name;
        var oldPaths = Array.ConvertAll(oldOrder.Split(','), P);
        var newPaths = Array.ConvertAll(newOrder.Split(','), P);
        var old = new Snapshot { fileOrder = oldPaths };
        var current = new Snapshot { fileOrder = newPaths };
        foreach (var path in oldPaths)
        {
            old.fileInfos.Store(path, new FileInfo { affectsGlobalScope = path.AsString() != "/module" });
        }
        foreach (var path in newPaths)
        {
            current.fileInfos.Store(path, new FileInfo { affectsGlobalScope = path.AsString() != "/module" });
        }
        Assert.Equal(changed, IncrementalUtil.globalFileOrderChanged(old, current));
    }

    [Fact]
    public void TestComputeHashMatchesGo()
    {
        // xxh3-128 of the text, big-endian hex (Go: hex.EncodeToString(xxh3.HashString128(text).Bytes())), as in the
        // reference tsc baselines.
        Assert.Equal("1fe659ed0634bb57b6dc25e9062f1162", IncrementalUtil.ComputeHash("export type Str = string;", false));
        Assert.Equal("1fe659ed0634bb57b6dc25e9062f1162-export type Str = string;", IncrementalUtil.ComputeHash("export type Str = string;", true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestBuildInfoCompilerOptionsCachedRoundTrip(bool empty)
    {
        var paths = new OrderedMap<string, string[]>();
        paths.Set("second", ["./second", "./fallback"]);
        paths.Set("first", []);
        var options = new CompilerOptions
        {
            Incremental = Tristate.TSTrue,
            Paths = paths,
            PathsBasePath = D("/project"),
            RootDirs = [D("/project/src"), D("/generated")],
            TypeRoots = [D("/project/types")],
            Types = ["custom"],
            CustomConditions = ["custom"],
            ModuleSuffixes = [".custom", ""],
            Lib = ["lib.es5.d.ts"],
        };
        if (empty)
        {
            options.Paths = new OrderedMap<string, string[]>();
            options.RootDirs = [];
            options.TypeRoots = [];
            options.Types = [];
            options.CustomConditions = [];
            options.ModuleSuffixes = [];
            options.Lib = [];
        }
        var program = newDeletionTestProgram(new()
        {
            ["/lib/lib.d.ts"] = deletionTestLib,
            ["/project/consumer.ts"] = "export {};",
        }, ["consumer.ts"], options, null);
        var (info, err) = IncrementalUtil.snapshotToBuildInfo(program.snapshot, program.program, TsPathUtil.RootedFilePathFromNormalized("/project/dist/state.tsbuildinfo"));
        Assert.Null(err);
        var (data, merr) = JsonUtil.Marshal(info);
        Assert.Null(merr);
        var restored = new BuildInfo();
        Assert.Null(JsonUtil.Unmarshal(data, restored));
        var cachedOptions = info.GetCompilerOptions(D("/project/dist"));
        var diskOptions = restored.GetCompilerOptions(D("/project/dist"));
        Assert.True(cachedOptions.Equals(diskOptions));
        Assert.False(TsOptionsUtil.CompilerOptionsAffectEmit(options, cachedOptions));
        Assert.False(TsOptionsUtil.CompilerOptionsAffectSemanticDiagnostics(options, cachedOptions));
        Assert.Equal([.. options.Paths.Keys()], [.. cachedOptions.Paths.Keys()]);
    }

    [Fact]
    public void TestDeletedGlobalInvalidatesAllSourceFiles()
    {
        var current = newDeletionTestProgram(new()
        {
            ["/lib/lib.d.ts"] = deletionTestLib,
            ["/project/consumer.ts"] = "export const unchanged = 1;",
        }, ["consumer.ts"], new CompilerOptions { Incremental = Tristate.TSTrue, NoEmit = Tristate.TSTrue }, null);
        var old = new IncrementalProgram(new Snapshot());
        current.snapshot.fileInfos.Range((path, info) =>
        {
            old.snapshot.fileInfos.Store(path, info);
            return true;
        });
        foreach (var path in new[] { P("/project/first.d.ts"), P("/project/second.d.ts") })
        {
            old.snapshot.fileInfos.Store(path, new FileInfo());
        }
        List<PathKey> deletedOrder()
        {
            var paths = new List<PathKey>();
            old.snapshot.fileInfos.Range((path, _) =>
            {
                if (!current.snapshot.fileInfos.Load(path).ok)
                {
                    paths.Add(path);
                }
                return true;
            });
            return paths;
        }
        var order = deletedOrder();
        Assert.True(order.SequenceEqual(deletedOrder()), "file iteration changed without writes");
        var (info, _) = old.snapshot.fileInfos.Load(order[^1]);
        info.affectsGlobalScope = true;
        var to = new toProgramSnapshot { program = current.program, snapshot = current.snapshot, oldProgram = old };
        to.handleFileDelete();
        Assert.True(to.globalFileRemoved && current.snapshot.changedFilesSet.Has(P("/project/consumer.ts")),
            $"global deletion after non-global deletion did not invalidate consumer: global={to.globalFileRemoved} changed={current.snapshot.changedFilesSet.Has(P("/project/consumer.ts"))}");
    }

    [Fact]
    public void TestUncheckedDeletedFilesDiscardPendingState()
    {
        var options = new CompilerOptions
        {
            Incremental = Tristate.TSTrue,
            NoEmit = Tristate.TSTrue,
            NoCheck = Tristate.TSTrue,
            TsBuildInfoFile = TsPathUtil.RootedFilePathFromNormalized("/project/state.tsbuildinfo"),
        };
        var files = new Dictionary<string, object>
        {
            ["/lib/lib.d.ts"] = deletionTestLib,
            ["/project/stable.ts"] = "export const stable = 1;",
        };
        var old = newDeletionTestProgram(files, ["stable.ts"], options, null);
        old.Emit(Context.Background, default);
        files["/project/first.ts"] = "export const first = 1;";
        files["/project/second.ts"] = "export const second = 1;";
        var added = newDeletionTestProgram(files, ["stable.ts", "first.ts", "second.ts"], options, old);
        added.Emit(Context.Background, default);
        foreach (var path in new[] { P("/project/first.ts"), P("/project/second.ts") })
        {
            Assert.True(added.snapshot.changedFilesSet.Has(path), $"new unchecked file {path.AsString()} not pending");
            added.snapshot.affectedFilesPendingEmit.Store(path, FileEmitKind.Js);
        }
        files.Remove("/project/first.ts");
        files.Remove("/project/second.ts");
        var current = newDeletionTestProgram(files, ["stable.ts"], options, added);
        foreach (var path in new[] { P("/project/first.ts"), P("/project/second.ts") })
        {
            Assert.False(current.snapshot.changedFilesSet.Has(path), $"removed unchecked file {path.AsString()} still in change set");
            Assert.False(current.snapshot.affectedFilesPendingEmit.Load(path).ok, $"removed file {path.AsString()} still pending emit");
        }
        var (info, err) = IncrementalUtil.snapshotToBuildInfo(current.snapshot, current.program, options.TsBuildInfoFile);
        Assert.Null(err);
        Assert.True((info.FileNames?.Count ?? 0) == (info.FileInfos?.Length ?? 0) && (info.ChangeFileSet?.Length ?? 0) == 0,
            $"invalid build-info file state: names={info.FileNames?.Count ?? 0} infos={info.FileInfos?.Length ?? 0} changes={info.ChangeFileSet?.Length ?? 0}");
    }

    [Theory]
    [InlineData(Tristate.TSFalse)]
    [InlineData(Tristate.TSTrue)]
    public void TestModuleDeletionPreservesUnrelatedCachedDiagnostics(Tristate skip)
    {
        var options = new CompilerOptions
        {
            Incremental = Tristate.TSTrue,
            NoEmit = Tristate.TSTrue,
            SkipDefaultLibCheck = skip,
            TsBuildInfoFile = TsPathUtil.RootedFilePathFromNormalized("/project/state.tsbuildinfo"),
        };
        var files = new Dictionary<string, object>
        {
            ["/lib/lib.d.ts"] = deletionTestLib,
            ["/project/consumer.ts"] = "export const unchanged = 1;",
            ["/project/module.d.ts"] = "export interface Unrelated {}",
        };
        var old = newDeletionTestProgram(files, ["consumer.ts", "module.d.ts"], options, null);
        old.GetSemanticDiagnostics(Context.Background, null);
        old.Emit(Context.Background, default);
        files.Remove("/project/module.d.ts");
        var current = newDeletionTestProgram(files, ["consumer.ts"], options, old);
        Assert.False(current.snapshot.changedFilesSet.Has(P("/project/consumer.ts")), "unrelated module deletion invalidated consumer");
        foreach (var file in current.GetSourceFiles())
        {
            var (previous, ok) = old.snapshot.semanticDiagnosticsPerFile.Load(file.PathKey());
            Assert.True(ok, $"initial diagnostics for {file.FileName().AsString()} were not cached");
            var (cached, cok) = current.snapshot.semanticDiagnosticsPerFile.Load(file.PathKey());
            Assert.True(cok && ReferenceEquals(cached, previous), $"unrelated cached diagnostics for {file.FileName().AsString()} not reused");
        }
    }

    [Fact]
    public void TestDeletedFilesCleanupAfterGlobalDeletion()
    {
        var current = newDeletionTestProgram(new() { ["/lib/lib.d.ts"] = deletionTestLib }, [],
            new CompilerOptions { Incremental = Tristate.TSTrue }, null);
        var old = new IncrementalProgram(new Snapshot());
        var deleted = new[] { P("/project/first.d.ts"), P("/project/second.d.ts"), P("/project/third.d.ts") };
        foreach (var path in deleted)
        {
            old.snapshot.fileInfos.Store(path, new FileInfo { affectsGlobalScope = true });
            current.snapshot.changedFilesSet.Add(path);
            current.snapshot.affectedFilesPendingEmit.Store(path, FileEmitKind.Js);
        }
        var to = new toProgramSnapshot { program = current.program, snapshot = current.snapshot, oldProgram = old };
        to.handleFileDelete();
        foreach (var path in deleted)
        {
            Assert.False(current.snapshot.changedFilesSet.Has(path), $"removed path {path.AsString()} still in change set");
            Assert.False(current.snapshot.affectedFilesPendingEmit.Load(path).ok, $"removed path {path.AsString()} still pending emit");
        }
        Assert.True(current.snapshot.buildInfoEmitPendingLoad(), "global deletion did not mark build info pending");
    }

    [Fact]
    public void TestRemovedPendingPathsWithoutFileInfo()
    {
        var options = new CompilerOptions
        {
            Incremental = Tristate.TSTrue,
            NoCheck = Tristate.TSTrue,
            NoEmit = Tristate.TSTrue,
            TsBuildInfoFile = TsPathUtil.RootedFilePathFromNormalized("/project/state.tsbuildinfo"),
        };
        var files = new Dictionary<string, object>
        {
            ["/lib/lib.d.ts"] = deletionTestLib,
            ["/project/stable.ts"] = "export const stable = 1;",
        };
        var old = newDeletionTestProgram(files, ["stable.ts"], options, null);
        old.Emit(Context.Background, default);
        old.snapshot.changedFilesSet.Add(P("/project/missing.ts"));
        old.snapshot.affectedFilesPendingEmit.Store(P("/project/missing.ts"), FileEmitKind.Js);
        var current = newDeletionTestProgram(files, ["stable.ts"], options, old);
        Assert.False(current.snapshot.changedFilesSet.Has(P("/project/missing.ts")), "removed pending path without file info was retained");
        Assert.False(current.snapshot.affectedFilesPendingEmit.Load(P("/project/missing.ts")).ok, "removed pending emit path without file info was retained");
        Assert.True(current.snapshot.buildInfoEmitPendingLoad(), "discarding obsolete pending state did not mark build info pending");
        var (info, err) = IncrementalUtil.snapshotToBuildInfo(current.snapshot, current.program, options.TsBuildInfoFile);
        Assert.Null(err);
        Assert.True((info.FileNames?.Count ?? 0) == (info.FileInfos?.Length ?? 0),
            $"invalid cached file state: names={info.FileNames?.Count ?? 0} infos={info.FileInfos?.Length ?? 0}");
    }

    [Fact]
    public void TestForEachDeletedFileVisitsEveryRemovedPath()
    {
        var order = new[] { P("/first.ts"), P("/second.ts"), P("/third.ts"), P("/fourth.ts") };
        void visitOrders(int index)
        {
            if (index != order.Length)
            {
                for (int next = index; next < order.Length; next++)
                {
                    (order[index], order[next]) = (order[next], order[index]);
                    visitOrders(index + 1);
                    (order[index], order[next]) = (order[next], order[index]);
                }
                return;
            }
            for (int retained = 0; retained < 16; retained++)
            {
                for (int global = 0; global < 16; global++)
                {
                    var current = new SyncMap<PathKey, FileInfo>();
                    var infos = new Dictionary<PathKey, FileInfo>();
                    var expected = new List<PathKey>();
                    for (int i = 0; i < order.Length; i++)
                    {
                        var path = order[i];
                        infos[path] = new FileInfo { affectsGlobalScope = (global & (1 << i)) != 0 };
                        if ((retained & (1 << i)) != 0)
                        {
                            current.Store(path, new FileInfo());
                        }
                        else
                        {
                            expected.Add(path);
                        }
                    }
                    current.Store(P("/new.ts"), new FileInfo());
                    var actual = new List<PathKey>();
                    IncrementalUtil.forEachDeletedFile(callback =>
                    {
                        foreach (var path in order)
                        {
                            Assert.True(callback(path, infos[path]), "deleted-file enumeration stopped early");
                        }
                    }, current, (path, info) =>
                    {
                        Assert.True(ReferenceEquals(info, infos[path]), "deleted-file callback lost old metadata");
                        actual.Add(path);
                    });
                    Assert.True(actual.SequenceEqual(expected), $"retained={retained} global={global}: callbacks differ");
                }
            }
        }
        visitOrders(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestGlobalDeletionPreservesSkippedLibraryDiagnostics(bool skipDefault)
    {
        var options = new CompilerOptions { Incremental = Tristate.TSTrue, NoEmit = Tristate.TSTrue };
        if (skipDefault)
        {
            options.SkipDefaultLibCheck = Tristate.TSTrue;
        }
        else
        {
            options.SkipLibCheck = Tristate.TSTrue;
        }
        var files = new Dictionary<string, object>
        {
            ["/lib/lib.d.ts"] = deletionTestLib + "interface LibraryConsumer { property: RemovedGlobal; }",
            ["/project/global.d.ts"] = "interface RemovedGlobal {}",
            ["/project/consumer.ts"] = "export const unchanged = 1;",
        };
        var old = newDeletionTestProgram(files, ["consumer.ts", "global.d.ts"], options, null);
        old.GetSemanticDiagnostics(Context.Background, null);
        old.Emit(Context.Background, default);
        files.Remove("/project/global.d.ts");
        var current = newDeletionTestProgram(files, ["consumer.ts"], options, old);
        foreach (var file in current.GetSourceFiles())
        {
            if (!current.program.IsSourceFileDefaultLibrary(file.PathKey()))
            {
                continue;
            }
            var (previous, ok) = old.snapshot.semanticDiagnosticsPerFile.Load(file.PathKey());
            var (cached, reused) = current.snapshot.semanticDiagnosticsPerFile.Load(file.PathKey());
            Assert.True(ok && reused && ReferenceEquals(cached, previous), $"skipped library diagnostics for {file.FileName().AsString()} not reused");
            Assert.False(current.snapshot.changedFilesSet.Has(file.PathKey()), $"global removal marked skipped library {file.FileName().AsString()} changed");
        }
        var diagnostics = current.GetSemanticDiagnostics(Context.Background, null) ?? [];
        Assert.Empty(diagnostics);
    }
}
