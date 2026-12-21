// Differential run of the estransforms port against tsgo over the test corpus; see
// tests/fixtures/estransformsoracle/corpus.py for how the input file is produced. The pipeline is the same as
// EsTransformsEmitTests. Runs only when ESCORPUS names the JSON file; mismatches go to "<file>.report.txt".
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.IO;
using System.Text;
using System.Text.Json;
using TsSharp.Binding;
using TsSharp.Core;
using TsSharp.Printing;
using TsSharp.Tests.Parsing;
using TsSharp.Transformers;
using TsSharp.Transformers.EsTransforms;
using TsSharp.Transformers.TsTransforms;
using Xunit;

namespace TsSharp.Tests.Transformers;

public class EsTransformsCorpusDiffTests
{
    [Fact]
    public void CorpusMatchesTsgo()
    {
        var path = System.Environment.GetEnvironmentVariable("ESCORPUS");
        if (string.IsNullOrEmpty(path))
        {
            Assert.Skip("set ESCORPUS to the corpus JSON (see tests/fixtures/estransformsoracle/corpus.py) to run this");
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
            // tsgo panics (failed debug assertions) must be matched by a throw here.
            if (actual == r[4] || (actual.StartsWith("PANIC") && r[4].StartsWith("PANIC")))
            {
                ok++;
                continue;
            }
            bad++;
            report.Append("=== ").Append(r[0]).Append("\n--- expected\n").Append(r[4]).Append("\n--- actual\n").Append(actual).Append('\n');
        }
        File.WriteAllText(path + ".report.txt", "ok " + ok + " mismatched " + bad + "\n" + report);
        Assert.Equal(0, bad);
    }

    private static string run(string target, string options, string input)
    {
        var compilerOptions = new CompilerOptions
        {
            Target = target switch
            {
                "es2015" => ScriptTarget.ES2015,
                "es2016" => ScriptTarget.ES2016,
                "es2017" => ScriptTarget.ES2017,
                "es2018" => ScriptTarget.ES2018,
                "es2019" => ScriptTarget.ES2019,
                "es2020" => ScriptTarget.ES2020,
                "es2021" => ScriptTarget.ES2021,
                "es2022" => ScriptTarget.ES2022,
                _ => ScriptTarget.ESNext,
            },
            Module = ModuleKind.ESNext,
        };
        foreach (var opt in options.Split(','))
        {
            if (opt == "define=false")
            {
                compilerOptions.UseDefineForClassFields = Tristate.TSFalse;
            }
            else if (opt == "expdec")
            {
                compilerOptions.ExperimentalDecorators = Tristate.TSTrue;
            }
        }
        var file = ParseTestUtil.ParseTypeScript(input, false /*jsx*/);
        BinderUtil.BindSourceFile(file);
        var emitContext = PrinterUtil.NewEmitContext();
        var opts = new TransformOptions
        {
            Context = emitContext,
            CompilerOptions = compilerOptions,
            Resolver = BinderUtil.NewReferenceResolver(compilerOptions, default),
            GetEmitModuleFormatOfFile = _ => compilerOptions.GetEmitModuleKind(),
        };
        file = TsTransformsUtil.NewTypeEraserTransformer(opts).TransformSourceFile(file);
        file = TsTransformsUtil.NewRuntimeSyntaxTransformer(opts).TransformSourceFile(file);
        if (compilerOptions.ExperimentalDecorators.IsTrue())
        {
            file = TsTransformsUtil.NewLegacyDecoratorsTransformer(opts).TransformSourceFile(file);
        }
        var tx = EsTransformsUtil.GetESTransformer(opts);
        if (tx != null)
        {
            file = tx.TransformSourceFile(file);
        }
        var printer = PrinterUtil.NewPrinter(new PrinterOptions { NewLine = NewLineKind.LF }, default(PrintHandlers), emitContext);
        var text = printer.EmitSourceFile(file);
        return text.EndsWith('\n') ? text[..^1] : text;
    }
}
