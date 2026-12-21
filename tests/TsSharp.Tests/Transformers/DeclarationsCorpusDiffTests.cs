// Differential run of the declaration emitter against tsgo over the compiler/conformance tests that ask for declaration
// emit; see tests/fixtures/dtsoracle/corpus.py (and corpus.sh) for how the input and expected output are produced. Each
// case runs exactly as in DeclarationsEmitTests. Runs only when DTSCORPUS names the directory holding corpus.json and
// corpus_expected.txt (DTSCORPUS_FILTER: only names containing it); mismatches go to <dir>/corpus_report.txt.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Xunit;

namespace TsSharp.Tests.Transformers;

public class DeclarationsCorpusDiffTests
{
    [Fact]
    public void CorpusMatchesTsgo()
    {
        var dir = Environment.GetEnvironmentVariable("DTSCORPUS");
        if (string.IsNullOrEmpty(dir))
        {
            Assert.Skip("set DTSCORPUS to the corpus directory (see tests/fixtures/dtsoracle/corpus.sh) to run this");
        }
        var cases = DeclarationsEmitTests.LoadCases(Path.Combine(dir, "corpus.json"));
        var filter = Environment.GetEnvironmentVariable("DTSCORPUS_FILTER"); // optional: only cases whose name contains this
        var expected = DeclarationsEmitTests.LoadExpected(Path.Combine(dir, "corpus_expected.txt"));
        var report = new StringBuilder();
        var mismatched = new List<string>();
        int ok = 0, tsgoPanics = 0;
        // The case being run, so that a crash of the test host (a stack overflow) still names it.
        using var progress = new StreamWriter(Path.Combine(dir, "corpus_progress.txt")) { AutoFlush = true };
        foreach (var c in cases)
        {
            if (!string.IsNullOrEmpty(filter) && !c.Name.Contains(filter, StringComparison.Ordinal))
            {
                continue;
            }
            var exp = expected[c.Name];
            progress.WriteLine(c.Name);
            // Go's goroutine stacks grow to 1 GB; give deeply nested inputs (the binder/checker stress tests) room too.
            string actual = null;
            var thread = new Thread(() => actual = DeclarationsEmitTests.RunCase(c), 1024 * 1024 * 1024);
            thread.Start();
            thread.Join();
            var panic = exp.IndexOf("\nPANIC: Debug failure.", StringComparison.Ordinal);
            if (panic >= 0)
            {
                // A failed tsgo assertion must fail here too, after the same output.
                var thrown = actual.IndexOf("\nEXCEPTION: DebugFailureException: ", StringComparison.Ordinal);
                if (thrown >= 0 && exp.Substring(0, panic) == actual.Substring(0, thrown))
                {
                    tsgoPanics++;
                    continue;
                }
            }
            else if (actual == exp)
            {
                ok++;
                continue;
            }
            mismatched.Add(c.Name);
            report.Append("##### ").Append(c.Name).Append("\n--- expected\n").Append(exp).Append("--- actual\n").Append(actual).Append('\n');
        }
        var summary = "ok " + ok + " mismatched " + mismatched.Count + " tsgo-assertion-failures-matched " + tsgoPanics + "\n";
        File.WriteAllText(Path.Combine(dir, "corpus_report.txt"), summary + string.Join("\n", mismatched) + "\n\n" + report);
        Assert.True(mismatched.Count == 0, summary);
    }
}
