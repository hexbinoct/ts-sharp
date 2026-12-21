// The real Program and Emitter, declaration emit included, against the reference .js baselines: each test below is a
// single-file compiler test of the reference checkout; its program is built over the bundled libs and emitted, and
// every output (.js and .d.ts) must equal its "//// [name]" section of the reference baseline. The whole suite is
// checked by `TsSharp.Baselines program --dts` (1865 of 1873 configurations identical; see docs/STATUS.md).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using TsSharp.Bundled;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsTest;
using Xunit;

namespace TsSharp.Tests.Compiler;

public class BaselineDeclarationEmitTests
{
    private static string TestData()
    {
        for (var dir = AppContext.BaseDirectory; dir != null; dir = Path.GetDirectoryName(dir))
        {
            var candidate = Path.Combine(dir, "external", "TypeScript", "tsc", "testdata");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    public static TheoryData<string, string, string, string, bool> Cases => new()
    {
        // test, configured baseline name, target, module, strict
        { "declFileEnums", "declFileEnums", "es2015", "", true },
        { "declarationEmitDefaultExport1", "declarationEmitDefaultExport1", "es2015", "", true },
        { "declarationEmitClassMemberNameConflict2", "declarationEmitClassMemberNameConflict2(target=es2015)", "es2015", "commonjs", false },
        { "declFileClassExtendsNull", "declFileClassExtendsNull(target=es2015)", "es2015", "", true },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void EmitMatchesReferenceBaseline(string test, string baseline, string target, string module, bool strict)
    {
        var testData = TestData();
        if (testData == null)
        {
            Assert.Skip("reference checkout not found");
        }
        var source = File.ReadAllText(Path.Combine(testData, "tests", "cases", "compiler", test + ".ts"));
        source = Regex.Replace(source, @"^\s*//\s*@\w+\s*:.*\r?\n", "", RegexOptions.Multiline);
        IFS fs = VfsTestUtil.FromMap(new Dictionary<string, object>(), TsPathUtil.CaseSensitive);
        fs = BundledUtil.WrapFS(fs);
        _ = fs.WriteFile(TsPathUtil.RootedFilePathFromNormalized("/src/" + test + ".ts"), source);
        var options = new CompilerOptions
        {
            Declaration = Tristate.TSTrue,
            Target = target == "es2015" ? ScriptTarget.ES2015 : ScriptTarget.ESNext,
            Module = module == "commonjs" ? ModuleKind.CommonJS : ModuleKind.None,
            Strict = strict ? Tristate.TSTrue : Tristate.TSFalse,
            NewLine = NewLineKind.CRLF, // the test harness default
        };
        var config = TsOptionsUtil.NewParsedCommandLine(options, [TsPathUtil.RootedFilePathFromNormalized("/src/" + test + ".ts")], null,
            TsPathUtil.RootedDirectoryPathFromNormalized("/src"), TsPathUtil.CaseSensitive);
        var (program, err) = CompilerUtil.NewProgram(Context.Background, new ProgramOptions
        {
            Config = config,
            SingleThreaded = Tristate.TSTrue,
            Host = CompilerUtil.NewCompilerHost(fs, TsPathUtil.RootedDirectoryPathFromNormalized(BundledUtil.LibPath), null, null, null),
        });
        Assert.Null(err);
        var outputs = new List<(string name, string text)>();
        var result = program.Emit(Context.Background, new EmitOptions
        {
            WriteFile = (fileName, text, data) =>
            {
                outputs.Add((fileName.AsString(), text));
                return null;
            },
        });
        Assert.NotNull(result);
        var reference = File.ReadAllText(Path.Combine(testData, "baselines", "reference", "compiler", baseline + ".js"));
        Assert.Contains(outputs, o => o.name.EndsWith(".d.ts", StringComparison.Ordinal));
        foreach (var (name, text) in outputs)
        {
            var header = "//// [" + TsPathUtil.GetBaseFileName(name) + "]\r\n";
            var at = reference.IndexOf(header, StringComparison.Ordinal);
            Assert.True(at >= 0, "no section for " + name);
            var section = reference.Substring(at + header.Length);
            var next = section.IndexOf("\r\n\r\n//// [", StringComparison.Ordinal);
            if (next >= 0)
            {
                section = section.Substring(0, next + 2);
            }
            Assert.Equal(section.TrimEnd('\r', '\n'), text.TrimEnd('\r', '\n'));
        }
    }
}
