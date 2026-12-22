// Ported from TypeScript v7.1.2: tsc/internal/testrunner/compiler_runner.go (runSingleConfigTest, newCompilerTest after
//   CompileFiles, verifyDiagnostics, verifyContentMapper, verifyJavaScriptOutput, verifySourceMapOutput,
//   verifySourceMapRecord, verifyTypesAndSymbols, verifyModuleResolution, contentMappedFileNames)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Baselines.Harness;
using TsSharp.Baselines.TsBaseline;
using TsSharp.Core;
using TsSharp.TsPath;

namespace TsSharp.Baselines.Baselines;

/// <summary>
/// The real producer: compiles each configured test with the ts-sharp compiler exactly as tsgo's compiler runner does
/// (pre-emit program, emit, post-emit program, the noCheck re-run for .js) and renders every baseline with the ported
/// tsbaseline writers.
/// </summary>
public sealed class CompilerBaselineProducer(string testDataPath) : IBaselineProducer
{
    public string Name => "compiler";

    public ProducedBaselines Produce(ConfiguredTest test, IReadOnlySet<BaselineKind> kinds, Context ctx)
    {
        var produced = new ProducedBaselines();
        var env = new HarnessEnvironment { TestDataPath = testDataPath, Context = ctx };
        CompilerTestCase testCase = test.Case;

        // runSingleConfigTest: makeUnitsFromTest + newCompilerTest.
        CompilerTestSetup setup;
        HarnessOptions harnessOptions;
        try
        {
            setup = ProgramBuilder.NewCompilerTest(testCase.FilePath, testCase.Content, test.Configuration!);
            var (compilerOptions, ho) = ProgramBuilder.GetCompileFilesOptions(setup.HarnessConfig, setup.TsConfig, setup.CurrentDirectory);
            harnessOptions = ho;
            // harnessutil.SkipUnsupportedCompilerOptions runs on the options of the compilation result, which are these
            // options; checking them before compiling is equivalent and avoids compiling skipped configurations.
            ProgramBuilder.SkipUnsupportedCompilerOptions(compilerOptions);
        }
        catch (Exception e) when (e is HarnessSkip or HarnessFatal or HarnessFatalException)
        {
            produced.NoBaselines = (e is HarnessSkip ? "skip: " : "fatal: ") + e.Message;
            return produced;
        }

        CompilationResult result;
        try
        {
            result = ProgramBuilder.CompileFiles(env, setup.ToBeCompiled, setup.OtherFiles, setup.HarnessConfig, setup.TsConfig, setup.CurrentDirectory, setup.Symlinks);
        }
        catch (Exception e) when (e is HarnessSkip or HarnessFatal)
        {
            produced.NoBaselines = (e is HarnessSkip ? "skip: " : "fatal: ") + e.Message;
            return produced;
        }

        // Content-mapped files are transformed during program construction; baseline the transformed text.
        TestFile withContentMappedText(TestFile file)
        {
            var sf = result.Program.GetSourceFile(TsPathUtil.ToRootedFilePath(file.UnitName, setup.CurrentDirectory));
            if (sf != null && sf.ContentMapper() != "")
            {
                return new TestFile { UnitName = file.UnitName, Content = sf.Text() };
            }
            return file;
        }
        var toBeCompiled = setup.ToBeCompiled.ConvertAll(withContentMappedText);
        var otherFiles = setup.OtherFiles.ConvertAll(withContentMappedText);
        var tsConfigFiles = setup.TsConfigFiles;
        var options = result.Options;
        harnessOptions = result.HarnessOptions;

        void run(BaselineKind kind, Func<string?> f)
        {
            if (!kinds.Contains(kind)) return;
            try
            {
                produced.Texts[kind] = f();
            }
            catch (Exception e)
            {
                produced.Crashes[kind] = e;
            }
        }

        // verifyDiagnostics
        run(BaselineKind.Errors, () =>
        {
            var files = new List<TestFile>(tsConfigFiles);
            files.AddRange(toBeCompiled);
            files.AddRange(otherFiles);
            Diagnostic[] diagnostics = result.Diagnostics;
            var contentMapped = ContentMappedFileNames(result);
            if (contentMapped != null)
            {
                files = files.FindAll(f => !contentMapped.Contains(f.UnitName));
                diagnostics = Array.FindAll(diagnostics, d => d.File() == null || !contentMapped.Contains(d.File().FileName().AsString()));
            }
            return ErrorBaseline.DoErrorBaseline(files, diagnostics, result.Options.Pretty.IsTrue());
        });
        bool declarationsAfterErrors = env.DeclarationsUnavailable;

        // verifyContentMapper (needs the content mapper host, which is not ported)
        run(BaselineKind.ContentMapper, () => ContentMappedFileNames(result) is null
            ? null
            : throw new NotImplementedException("port: testutil/tsbaseline/contentmapper_baseline.go:DoContentMapperBaseline (needs the content mapper host)"));

        // verifyJavaScriptOutput
        if (setup.HasNonDtsFiles && !CompilerTestLoader.SkippedEmitTests.Contains(testCase.BaseName))
        {
            run(BaselineKind.Js, () => JsEmitBaseline.DoJSEmitBaseline(env, testCase.Header, options, result, tsConfigFiles, toBeCompiled, otherFiles, harnessOptions));
        }

        // verifySourceMapOutput
        run(BaselineKind.JsMap, () =>
        {
            var (ran, text) = SourceMapBaselines.DoSourcemapBaseline(env, options, result, harnessOptions);
            return ran ? text : null;
        });

        // verifySourceMapRecord
        run(BaselineKind.SourceMapRecord, () => SourceMapBaselines.DoSourcemapRecordBaseline(options, result));

        // verifyTypesAndSymbols
        if (!harnessOptions.NoTypesAndSymbols && (kinds.Contains(BaselineKind.Types) || kinds.Contains(BaselineKind.Symbols)))
        {
            var program = result.Program;
            var allFiles = new List<TestFile>(toBeCompiled);
            allFiles.AddRange(otherFiles);
            allFiles = allFiles.FindAll(f => program.GetSourceFile(TsPathUtil.ToRootedFilePath(f.UnitName, setup.CurrentDirectory)) != null);
            object fullWalker = TypeSymbolBaseline.NewTypeWriterWalker(program, result.Diagnostics.Length > 0);
            run(BaselineKind.Types, () => TypeSymbolBaseline.GenerateBaseline(allFiles, fullWalker, testCase.Header, false));
            run(BaselineKind.Symbols, () => TypeSymbolBaseline.GenerateBaseline(allFiles, fullWalker, testCase.Header, true));
        }

        // verifyModuleResolution
        if (options.TraceResolution.IsTrue())
        {
            run(BaselineKind.Trace, () => SourceMapBaselines.DoModuleResolutionBaseline(result.Trace));
        }

        if (env.DeclarationsUnavailable)
        {
            // Without declaration emit the .d.ts sections, declaration maps and declaration diagnostics are missing.
            foreach (BaselineKind k in new[] { BaselineKind.Js, BaselineKind.JsMap, BaselineKind.SourceMapRecord })
            {
                if (kinds.Contains(k)) produced.Approximate.Add(k);
            }
            if (declarationsAfterErrors && kinds.Contains(BaselineKind.Errors)) produced.Approximate.Add(BaselineKind.Errors);
        }
        if (env.IncrementalUnavailable)
        {
            foreach (BaselineKind k in kinds) produced.Approximate.Add(k);
        }
        return produced;
    }

    /// <summary>compiler_runner.go: contentMappedFileNames (null when there are none).</summary>
    private static HashSet<string>? ContentMappedFileNames(CompilationResult result)
    {
        var program = result.Program.Program();
        HashSet<string>? mapped = null;
        foreach (SourceFile file in result.Program.GetSourceFiles())
        {
            if (program.GetContentMapper(file) != null)
            {
                mapped ??= new HashSet<string>(StringComparer.Ordinal);
                mapped.Add(file.FileName().AsString());
            }
        }
        return mapped;
    }
}
