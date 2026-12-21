// Differential run of the moduletransforms port against tsgo over the test corpus; see
// tests/fixtures/moduletransformsoracle/corpus.py for how the input file is produced. The pipeline is the same as
// ModuleTransformsEmitTests. Runs only when MODCORPUS names the JSON file; mismatches go to "<file>.report.txt".
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.IO;
using System.Text;
using System.Text.Json;
using TsSharp.Core;
using TsSharp.Printing;
using Xunit;

namespace TsSharp.Tests.Transformers;

public class ModuleTransformsCorpusDiffTests
{
    [Fact]
    public void CorpusMatchesTsgo()
    {
        var path = System.Environment.GetEnvironmentVariable("MODCORPUS");
        if (string.IsNullOrEmpty(path))
        {
            Assert.Skip("set MODCORPUS to the corpus JSON (see tests/fixtures/moduletransformsoracle/corpus.py) to run this");
        }
        var rows = JsonSerializer.Deserialize<string[][]>(File.ReadAllText(path));
        var report = new StringBuilder();
        int ok = 0, bad = 0;
        foreach (var r in rows)
        {
            string actual;
            try
            {
                actual = run(r[1], r[2], r[3]);
            }
            catch (System.Exception e)
            {
                actual = "PANIC: " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace;
            }
            // tsgo panics must be matched by a throw here.
            if (actual == r[4] || (actual.StartsWith("PANIC") && r[4].StartsWith("PANIC")))
            {
                ok++;
                continue;
            }
            bad++;
            report.Append("=== ").Append(r[0]).Append(' ').Append(r[1]).Append("\n--- expected\n").Append(r[4]).Append("\n--- actual\n").Append(actual).Append('\n');
        }
        File.WriteAllText(path + ".report.txt", "ok " + ok + " mismatched " + bad + "\n" + report);
        Assert.Equal(0, bad);
    }

    private static string run(string fileName, string options, string input)
    {
        var (emitContext, file) = ModuleTransformsEmitTests.Transform(fileName, options, input, checkParse: false);
        var printer = PrinterUtil.NewPrinter(new PrinterOptions { NewLine = NewLineKind.LF }, default(PrintHandlers), emitContext);
        var text = printer.EmitSourceFile(file);
        return text.EndsWith('\n') ? text[..^1] : text;
    }
}
