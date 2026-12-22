// Ported from TypeScript v7.1.2: tsc/internal/execute/tsctests/runner.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
//
// The test tables of tsc_test.go / showconfig_test.go (and the tsbuild/watch ones) are not transcribed: their inputs are
// dumped from tsgo by tests/fixtures/tsccases (run.sh), edits as the file system changes each Go edit function made.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using TsSharp.Baselines.Infrastructure;
using TsSharp.Baselines.TsBaseline;
using TsSharp.Core;
using TsSharp.Execute;
using TsSharp.Execute.Tsc;
using TsSharp.Json;
using TsSharp.TsPath;
using TsSharp.Vfs.VfsTest;

namespace TsSharp.Baselines.Tsc;

/// <summary>One recorded change of an edit (write, remove, touch, symlink, mkdir).</summary>
public sealed class TscEditOp
{
    public string Op = "";
    public string Path = "";
    public string Content;
}

/// <summary>Go: <c>tsctests.tscEdit</c> (the edit function replaced by its recorded file system changes).</summary>
public sealed class TscEdit
{
    public string Caption = "";
    public string[] CommandLineArgs;
    public string ExpectedDiff = "";
    public List<TscEditOp> Ops = [];
}

/// <summary>Go: <c>tsctests.tscInput</c>.</summary>
public sealed class TscCase
{
    public string Subfolder = "";
    public string Scenario = "";
    public string SubScenario = "";
    public string[] CommandLineArgs;
    public List<(string path, string content, string symlink)> Files = [];
    public string Cwd = "";
    public Dictionary<string, string> Env;
    public bool? OutputIsTTY;
    public bool IgnoreCase;
    public string WindowsStyleRoot = "";
    public List<TscEdit> Edits = [];

    public string BaselineFileName => SubScenario.Replace(" ", "-", StringComparison.Ordinal) + ".js";

    public string Name => Subfolder + "/" + Scenario + "/" + BaselineFileName;

    internal Dictionary<string, object> ToFileMap()
    {
        var map = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (path, content, symlink) in Files)
        {
            map[path] = symlink != null ? MapFS.Symlink(symlink) : content;
        }
        return map;
    }

    public static List<TscCase> Load(string casesJson)
    {
        var err = JsonUtil.Unmarshal(GoText.ReadFile(casesJson), out object root);
        if (err != null)
        {
            throw new InvalidOperationException("cannot read " + casesJson + ": " + err.Message);
        }
        var result = new List<TscCase>();
        foreach (var item in (object[])root)
        {
            var c = (Dictionary<string, object>)item;
            var tc = new TscCase
            {
                Subfolder = (string)c["subfolder"],
                Scenario = (string)c["scenario"],
                SubScenario = (string)c["subScenario"],
                CommandLineArgs = strings(c.GetValueOrDefault("commandLineArgs")),
                Cwd = c.GetValueOrDefault("cwd") as string ?? "",
                IgnoreCase = c.GetValueOrDefault("ignoreCase") is true,
                WindowsStyleRoot = c.GetValueOrDefault("windowsStyleRoot") as string ?? "",
                OutputIsTTY = c.GetValueOrDefault("outputIsTTY") as bool?,
            };
            if (c.GetValueOrDefault("env") is Dictionary<string, object> env)
            {
                tc.Env = [];
                foreach (var kv in env)
                {
                    tc.Env[kv.Key] = (string)kv.Value;
                }
            }
            foreach (var kv in (Dictionary<string, object>)c["files"])
            {
                var f = (Dictionary<string, object>)kv.Value;
                tc.Files.Add((kv.Key, f.GetValueOrDefault("content") as string, f.GetValueOrDefault("symlink") as string));
            }
            foreach (var e in (object[])c["edits"])
            {
                var ed = (Dictionary<string, object>)e;
                var edit = new TscEdit
                {
                    Caption = (string)ed["caption"],
                    CommandLineArgs = ed.GetValueOrDefault("hasArgs") is true ? strings(ed.GetValueOrDefault("commandLineArgs")) ?? [] : null,
                    ExpectedDiff = ed.GetValueOrDefault("expectedDiff") as string ?? "",
                };
                foreach (var o in (object[])ed["ops"] ?? [])
                {
                    var op = (Dictionary<string, object>)o;
                    edit.Ops.Add(new TscEditOp { Op = (string)op["op"], Path = (string)op["path"], Content = op.GetValueOrDefault("content") as string });
                }
                tc.Edits.Add(edit);
            }
            result.Add(tc);
        }
        return result;
    }

    private static string[] strings(object value) => value is object[] a ? Array.ConvertAll(a, static x => (string)x) : null;
}

/// <summary>Go: <c>(*tscInput).executeCommand</c>, <c>run</c> and <c>getDiffForIncremental</c>.</summary>
public static class TscRunner
{
    internal static CommandLineResult executeCommand(Context ctx, TestSys sys, StringBuilder baselineBuilder, string[] commandLineArgs)
    {
        baselineBuilder.Append("tsc ").Append(string.Join(" ", commandLineArgs ?? [])).Append('\n');
        var result = ExecuteUtil.CommandLine(ctx, sys, commandLineArgs, sys);
        baselineBuilder.Append(result.Status switch
        {
            ExitStatus.Success => "ExitStatus:: Success",
            ExitStatus.DiagnosticsPresent_OutputsSkipped => "ExitStatus:: DiagnosticsPresent_OutputsSkipped",
            ExitStatus.DiagnosticsPresent_OutputsGenerated => "ExitStatus:: DiagnosticsPresent_OutputsGenerated",
            ExitStatus.InvalidProject_OutputsSkipped => "ExitStatus:: InvalidProject_OutputsSkipped",
            ExitStatus.ProjectReferenceCycle_OutputsSkipped => "ExitStatus:: ProjectReferenceCycle_OutputsSkipped",
            ExitStatus.NotImplemented => "ExitStatus:: NotImplemented",
            ExitStatus.Cancelled => "ExitStatus:: Cancelled",
            _ => throw new InvalidOperationException("UnknownExitStatus " + (int)result.Status),
        });
        return result;
    }

    /// <summary>Produces the baseline text of one case; <paramref name="unexpectedDiff"/> collects what Go reports with t.Errorf.</summary>
    public static string Run(TscCase test, out string unexpectedDiffText)
    {
        var ctx = Context.Background;
        // initial test tsc compile
        var baselineBuilder = new StringBuilder();
        var sys = TestSys.newTestSys(test, false);
        baselineBuilder
            .Append("currentDirectory::")
            .Append(sys.GetCurrentDirectory().AsString())
            .Append("\nuseCaseSensitiveFileNames::")
            .Append(sys.FS().CaseSensitivity() == CaseSensitivity.CaseSensitive ? "true" : "false")
            .Append("\nInput::\n");
        sys.baselineFSwithDiff(baselineBuilder);
        var result = executeCommand(ctx, sys, baselineBuilder, test.CommandLineArgs);
        sys.serializeState(baselineBuilder);
        if (result.Watcher != null && sys.mockWatchBackend.HasWatches())
        {
            baselineBuilder.Append(sys.mockWatchBackend.WatchState());
        }
        var unexpectedDiff = new StringBuilder();
        unexpectedDiff.Append(sys.baselinePrograms(baselineBuilder, "Initial build"));

        for (int index = 0; index < test.Edits.Count; index++)
        {
            var edit = test.Edits[index];
            sys.clearOutput();
            var commandLineArgs = edit.CommandLineArgs ?? test.CommandLineArgs;
            baselineBuilder.Append("\n\nEdit [").Append(index).Append("]:: ").Append(edit.Caption).Append('\n');
            foreach (var op in edit.Ops)
            {
                sys.applyEditOp(op);
            }
            var changedPaths = sys.fsDiffer.ChangedPaths();
            sys.baselineFSwithDiff(baselineBuilder);

            if (result.Watcher == null)
            {
                executeCommand(ctx, sys, baselineBuilder, commandLineArgs);
            }
            else
            {
                sys.mockWatchBackend.SendChangedPaths(changedPaths);
                result.Watcher.DoCycle(ctx);
            }
            sys.serializeState(baselineBuilder);
            if (result.Watcher != null && sys.mockWatchBackend.HasWatches())
            {
                baselineBuilder.Append(sys.mockWatchBackend.WatchState());
            }
            unexpectedDiff.Append(sys.baselinePrograms(baselineBuilder, "Edit [" + index + "]:: " + edit.Caption + "\n"));

            // Compute build with all the edits
            var nonIncrementalSys = TestSys.newTestSys(test, true);
            for (int i = 0; i <= index; i++)
            {
                foreach (var op in test.Edits[i].Ops)
                {
                    nonIncrementalSys.applyEditOp(op);
                }
            }
            ExecuteUtil.CommandLine(ctx, nonIncrementalSys, commandLineArgs, nonIncrementalSys);

            string diff = getDiffForIncremental(sys, nonIncrementalSys);
            if (diff != "")
            {
                baselineBuilder.Append("\n\nDiff:: ").Append(edit.ExpectedDiff == "" ? "!!! Unexpected diff, please review and either fix or write explanation as expectedDiff !!!" : edit.ExpectedDiff).Append('\n');
                baselineBuilder.Append(diff);
                if (edit.ExpectedDiff == "")
                {
                    unexpectedDiff.Append("Edit [").Append(index).Append("]:: ").Append(edit.Caption).Append("\n!!! Unexpected diff, please review and either fix or write explanation as expectedDiff !!!\n").Append(diff).Append('\n');
                }
            }
            else if (edit.ExpectedDiff != "")
            {
                baselineBuilder.Append("\n\nDiff:: ").Append(edit.ExpectedDiff).Append(" !!! Diff not found but explanation present, please review and remove the explanation !!!\n");
                unexpectedDiff.Append("Edit [").Append(index).Append("]:: ").Append(edit.Caption).Append("\n!!! Diff not found but explanation present, please review and remove the explanation !!!\n");
            }
        }
        unexpectedDiffText = unexpectedDiff.ToString();
        return baselineBuilder.ToString();
    }

    internal static string getDiffForIncremental(TestSys incrementalSys, TestSys nonIncrementalSys)
    {
        var diffBuilder = new StringBuilder();

        var nonIncrementalOutputs = nonIncrementalSys.fs.writtenFiles.ToSlice();
        GoSort.SortFunc<RootedFilePath>(nonIncrementalOutputs, static (a, b) => StringUtil.CompareCodePoints(a.AsString(), b.AsString()));
        foreach (var nonIncrementalOutput in nonIncrementalOutputs)
        {
            string nonIncrementalOutputText = nonIncrementalOutput.AsString();
            if (nonIncrementalOutput.ExtensionIs(TsPathUtil.ExtensionTsBuildInfo) ||
                nonIncrementalOutputText.EndsWith(".readable.baseline.txt", StringComparison.Ordinal))
            {
                // Just check existence
                if (!incrementalSys.fsFromFileMap().FileExists(nonIncrementalOutput))
                {
                    diffBuilder.Append(Patience.DiffText("nonIncremental " + nonIncrementalOutputText, "incremental " + nonIncrementalOutputText, "Exists", ""));
                    diffBuilder.Append('\n');
                }
            }
            else
            {
                var (nonIncrementalText, ok) = nonIncrementalSys.fsFromFileMap().ReadFile(nonIncrementalOutput);
                if (!ok)
                {
                    throw new InvalidOperationException("Written file not found " + nonIncrementalOutputText);
                }
                var (incrementalText, incOk) = incrementalSys.fsFromFileMap().ReadFile(nonIncrementalOutput);
                if (!incOk || incrementalText != nonIncrementalText)
                {
                    diffBuilder.Append(Patience.DiffText("nonIncremental " + nonIncrementalOutputText, "incremental " + nonIncrementalOutputText, nonIncrementalText, incrementalText ?? ""));
                    diffBuilder.Append('\n');
                }
            }
        }

        string incrementalOutput = incrementalSys.getOutput(true);
        string nonIncrementalOutputLog = nonIncrementalSys.getOutput(true);
        if (incrementalOutput != nonIncrementalOutputLog)
        {
            diffBuilder.Append(Patience.DiffText("nonIncremental.output.txt", "incremental.output.txt", nonIncrementalOutputLog, incrementalOutput));
        }
        return diffBuilder.ToString();
    }
}
