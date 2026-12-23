// Ported from TypeScript v7.1.2: tsc/internal/testutil/harnessutil/harnessutil.go (CompileFiles, CompileFilesEx,
//   compileFilesWithHost, getCheckerDiagnostics, emitInOrder, queryNodes, CompilationResult, newCompilationResult,
//   getOutputPath, GetNumberOfJSFiles, GetInputsAndOutputsForFile, GetOutput, createProgram),
//   tsc/internal/testutil/harnessutil/recorderfs.go, checkorderfuzz.go (fuzzBasicQueryKinds, fuzzQueryResult: the
//   part the typesfirst check order uses).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Bundled;
using TsSharp.Checking;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.OutputPathing;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Baselines.Harness;

/// <summary>
/// Per-run state the Go harness gets from <c>t</c> (its context) plus what this port records about parts of the
/// pipeline that are not ported yet, so that the baselines produced without them can be told apart.
/// </summary>
public sealed class HarnessEnvironment
{
    public required string TestDataPath { get; init; }

    /// <summary>Go: <c>t.Context()</c>. Cancelled when the test file times out.</summary>
    public Context Context { get; init; } = Context.Background;

    /// <summary>Set when the declarations transformer (lane 16; a shim until it lands) was needed and the harness went on
    /// without it: no .d.ts output and no declaration diagnostics.</summary>
    public bool DeclarationsUnavailable { get; set; }

    /// <summary>Set when the test needs an incremental program (not ported): a plain program is used instead.</summary>
    public bool IncrementalUnavailable { get; set; }

    /// <summary>True when the shimmed declarations transformer threw.</summary>
    public static bool IsDeclarationsShim(Exception e)
    {
        for (Exception x = e; x is not null; x = x.InnerException)
        {
            if (x is NotImplementedException && x.Message.StartsWith("port: transformers/declarations/", StringComparison.Ordinal)) return true;
            if (x is AggregateException agg)
            {
                foreach (Exception inner in agg.InnerExceptions)
                {
                    if (IsDeclarationsShim(inner)) return true;
                }
            }
        }
        return false;
    }
}

/// <summary>Go: <c>harnessutil.OutputRecorderFS</c>.</summary>
public sealed class OutputRecorderFS(IFS inner) : IFS
{
    private readonly Lock _outputsMut = new();
    private Dictionary<RootedFilePath, int> _outputsMap;
    private readonly List<(RootedFilePath path, TestFile file)> _outputs = [];

    public CaseSensitivity CaseSensitivity() => inner.CaseSensitivity();
    public bool FileExists(RootedFilePath path) => inner.FileExists(path);
    public (string contents, bool ok) ReadFile(RootedFilePath path) => inner.ReadFile(path);
    public Exception AppendFile(RootedFilePath path, string data) => inner.AppendFile(path, data);
    public Exception Remove(RootedPath path) => inner.Remove(path);
    public Exception Chtimes(RootedPath path, DateTime aTime, DateTime mTime) => inner.Chtimes(path, aTime, mTime);
    public bool DirectoryExists(RootedDirectoryPath path) => inner.DirectoryExists(path);
    public Entries GetAccessibleEntries(RootedDirectoryPath path) => inner.GetAccessibleEntries(path);
    public IFileInfo Stat(RootedPath path) => inner.Stat(path);
    public RootedPath Realpath(RootedPath path) => inner.Realpath(path);

    public Exception WriteFile(RootedFilePath path, string data)
    {
        var err = inner.WriteFile(path, data);
        if (err != null)
        {
            return err;
        }
        var realPath = TsPathUtil.RootedFilePathFromPath(Realpath(path.AsPath()));
        lock (_outputsMut)
        {
            var file = new TestFile { UnitName = realPath.AsString(), Content = data };
            if (_outputsMap != null && _outputsMap.TryGetValue(realPath, out int index))
            {
                _outputs[index] = (path: realPath, file);
            }
            else
            {
                index = _outputs.Count;
                _outputsMap ??= [];
                _outputsMap[realPath] = index;
                _outputs.Add((realPath, file));
            }
        }
        return null;
    }

    internal List<(RootedFilePath path, TestFile file)> RecordedOutputs()
    {
        lock (_outputsMut)
        {
            return [.. _outputs];
        }
    }

    /// <summary>Port-only: the number of recorded outputs, to roll back an emit that failed in a shimmed transformer.</summary>
    internal int Mark()
    {
        lock (_outputsMut)
        {
            return _outputs.Count;
        }
    }

    /// <summary>Port-only: forgets the outputs recorded after <see cref="Mark"/>.</summary>
    internal void ResetTo(int mark)
    {
        lock (_outputsMut)
        {
            for (int i = _outputs.Count - 1; i >= mark; i--)
            {
                _outputsMap.Remove(_outputs[i].path);
                _outputs.RemoveAt(i);
            }
        }
    }
}

/// <summary>Go: <c>harnessutil.CompilationOutput</c>.</summary>
public sealed class CompilationOutput
{
    public List<TestFile> Inputs;
    public TestFile JS;
    public TestFile DTS;
    public TestFile Map;
}

/// <summary>Go: <c>harnessutil.CompilationResult</c>.</summary>
public sealed class CompilationResult
{
    public Diagnostic[] Diagnostics;
    public EmitResult Result;
    public ProgramLike Program;
    public CompilerOptions Options;
    public HarnessOptions HarnessOptions;
    public OrderedMap<RootedFilePath, TestFile> JS = new();
    public OrderedMap<RootedFilePath, TestFile> DTS = new();
    public OrderedMap<RootedFilePath, TestFile> Maps = new();
    public Dictionary<string, string> Symlinks;
    public Func<Dictionary<string, string>, CompilationResult> Repeat;
    internal readonly List<TestFile> outputs = [];
    internal readonly List<TestFile> inputs = [];
    internal readonly OrderedMap<RootedFilePath, CompilationOutput> inputsAndOutputs = new();
    public string Trace = "";
    public CompilerHost Host;
    internal RootedDirectoryPath currentDirectory;

    /// <summary>harnessutil.go: getOutputPath.</summary>
    internal RootedFilePath getOutputPath(RootedFilePath filePath, string ext)
    {
        var outputPath = filePath;
        RootedDirectoryPath outDir;
        if (ext == ".d.ts" || ext == ".d.mts" || ext == ".d.cts" || (ext.EndsWith(".ts", StringComparison.Ordinal) && ext.Contains(".d.", StringComparison.Ordinal)))
        {
            outDir = Options.DeclarationDir;
            if (outDir.IsEmpty)
            {
                outDir = Options.OutDir;
            }
        }
        else
        {
            outDir = Options.OutDir;
        }
        if (!outDir.IsEmpty)
        {
            var common = Program.CommonSourceDirectory();
            if (!common.IsEmpty)
            {
                var (relativePath, ok) = Host.FS().CaseSensitivity().RelativePathFromDirectory(common, filePath);
                if (ok)
                {
                    var outputDirectory = Options.OutDir;
                    if (outputDirectory.IsEmpty)
                    {
                        outputDirectory = outDir;
                    }
                    outputPath = outputDirectory.ResolveRelativeFile(relativePath);
                }
            }
        }
        if (ext == outputPath.DeclarationEmitExtension())
        {
            var declarationPath = OutputPathsUtil.ChangeToDeclarationExtension(filePath, Program.Program());
            return outputPath.Directory().ResolveFile(declarationPath.BaseName());
        }
        return outputPath.ChangeExtension(ext);
    }

    public IFS FS() => Host.FS();

    public int GetNumberOfJSFiles(bool includeJson)
    {
        if (includeJson)
        {
            return JS.Size();
        }
        int count = 0;
        foreach (var file in JS.Values())
        {
            if (!TsPathUtil.FileExtensionIs(file.UnitName, TsPathUtil.ExtensionJson))
            {
                count++;
            }
        }
        return count;
    }

    public List<TestFile> Inputs() => inputs;

    public List<TestFile> Outputs() => outputs;

    public RootedDirectoryPath CurrentDirectory() => currentDirectory;

    public CompilationOutput GetInputsAndOutputsForFile(string path) => inputsAndOutputs.GetOrZero(currentDirectory.ResolveFile(path));

    public List<TestFile> GetInputsForFile(string path) => GetInputsAndOutputsForFile(path)?.Inputs;

    public TestFile GetOutput(string path, string kind)
    {
        var outputs = GetInputsAndOutputsForFile(path);
        if (outputs != null)
        {
            switch (kind)
            {
                case "js":
                    return outputs.JS;
                case "dts":
                    return outputs.DTS;
                case "map":
                    return outputs.Map;
            }
        }
        return null;
    }
}

public static partial class ProgramBuilder
{
    /// <summary>harnessutil.go: CompileFiles.</summary>
    public static CompilationResult CompileFiles(
        HarnessEnvironment env,
        List<TestFile> inputFiles,
        List<TestFile> otherFiles,
        Dictionary<string, string> testConfig,
        ParsedCommandLine tsconfig,
        RootedDirectoryPath currentDirectory,
        Dictionary<string, string> symlinks)
    {
        var (compilerOptions, harnessOptions) = GetCompileFilesOptions(testConfig, tsconfig, currentDirectory);
        return CompileFilesEx(env, inputFiles, otherFiles, harnessOptions, compilerOptions, currentDirectory, symlinks, tsconfig);
    }

    /// <summary>harnessutil.go: CompileFilesEx.</summary>
    public static CompilationResult CompileFilesEx(
        HarnessEnvironment env,
        List<TestFile> inputFiles,
        List<TestFile> otherFiles,
        HarnessOptions harnessOptions,
        CompilerOptions compilerOptions,
        RootedDirectoryPath currentDirectory,
        Dictionary<string, string> symlinks,
        ParsedCommandLine tsconfig)
    {
        var (config, fsys) = CreateCompileFilesInputs(env.TestDataPath, inputFiles, otherFiles, harnessOptions, compilerOptions, currentDirectory, symlinks, tsconfig);
        var fs = new OutputRecorderFS(fsys);
        // Content mappers, when trusted, are served in-process by the test mapper (see contentmappertest).
        // The host is shared by the pre- and post-emit programs and torn down when this compilation finishes.
        var (contentMapperHost, contentMapperProject) = NewContentMapperHost(compilerOptions, config);
        CompilationResult result;
        TracerForBaselining tracer;
        try
        {
            var host = createCompilerHost(fs, TsPathUtil.RootedDirectoryPathFromNormalized(BundledUtil.LibPath), currentDirectory, contentMapperProject, out tracer);
            result = compileFilesWithHost(env, host, fs, config, harnessOptions);
        }
        finally
        {
            contentMapperProject?.Close();
            contentMapperHost?.Close();
        }
        result.Symlinks = symlinks;
        result.Trace = tracer.ToString();
        // fuzzCheckOrder only runs with TS_CHECK_ORDER_FUZZ set; it never writes baselines.
        result.Repeat = testConfig =>
        {
            var newHarnessOptions = harnessOptions.Clone();
            var newCompilerOptions = compilerOptions.Clone();
            SetOptionsFromTestConfig(testConfig, newCompilerOptions, newHarnessOptions, currentDirectory, false);
            return CompileFilesEx(env, inputFiles, otherFiles, newHarnessOptions, newCompilerOptions, currentDirectory, symlinks, tsconfig);
        };
        return result;
    }

    /// <summary>harnessutil.go: createCompilerHost.</summary>
    private static CachingHost createCompilerHost(IFS fs, RootedDirectoryPath defaultLibraryPath, RootedDirectoryPath currentDirectory, Project contentMapperProject, out TracerForBaselining tracer)
    {
        var t = new TracerForBaselining(currentDirectory, fs.CaseSensitivity(), new StringBuilder());
        tracer = t;
        return new CachingHost(CompilerUtil.NewCompilerHost(fs, defaultLibraryPath, null, t.Trace, contentMapperProject));
    }

    /// <summary>harnessutil.go: compileFilesWithHost.</summary>
    private static CompilationResult compileFilesWithHost(HarnessEnvironment env, CompilerHost host, OutputRecorderFS recorder, ParsedCommandLine config, HarnessOptions harnessOptions)
    {
        var ctx = env.Context;

        var preErrors = new List<Diagnostic>();
        var preCompilerOptions = config.CompilerOptions().Clone();
        preCompilerOptions.TraceResolution = Tristate.TSFalse;
        var preConfig = TsOptionsUtil.NewParsedCommandLine(
            preCompilerOptions,
            config.FileNames(),
            config.ProjectReferences(),
            config.BaseDirectory(),
            config.CaseSensitivity());
        preConfig.ParsedConfig.ContentMappers = config.ContentMappers();
        preConfig.ConfigFile = config.ConfigFile;
        preConfig.Errors = config.Errors;
        var preProgram = createProgram(env, host, preConfig);
        preErrors.AddRange(preProgram.GetConfigFileParsingDiagnostics() ?? []);
        preErrors.AddRange(preProgram.GetProgramDiagnostics() ?? []);
        preErrors.AddRange(preProgram.GetSyntacticDiagnostics(ctx, null) ?? []);
        preErrors.AddRange(getCheckerDiagnostics(env, host, preConfig, preProgram, harnessOptions.CheckOrder));
        if (harnessOptions.CaptureSuggestions)
        {
            preErrors.AddRange(preProgram.GetSuggestionDiagnostics(ctx, null) ?? []);
        }
        if (preProgram.Options().GetEmitDeclarations())
        {
            preErrors.AddRange(getDeclarationDiagnostics(env, preProgram));
        }
        var preSorted = CompilerUtil.SortAndDeduplicateDiagnostics([.. preErrors]);

        var postProgram = createProgram(env, host, config);
        var emitResult = emitInOrder(env, host, recorder, config, postProgram, harnessOptions.CheckOrder);
        var postErrors = new List<Diagnostic>();
        postErrors.AddRange(postProgram.GetConfigFileParsingDiagnostics() ?? []);
        postErrors.AddRange(postProgram.GetProgramDiagnostics() ?? []);
        postErrors.AddRange(postProgram.GetSyntacticDiagnostics(ctx, null) ?? []);
        postErrors.AddRange(getCheckerDiagnostics(env, host, config, postProgram, harnessOptions.CheckOrder));
        if (postProgram.Options().GetEmitDeclarations())
        {
            postErrors.AddRange(getDeclarationDiagnostics(env, postProgram));
        }
        if (harnessOptions.CaptureSuggestions)
        {
            postErrors.AddRange(postProgram.GetSuggestionDiagnostics(ctx, null) ?? []);
        }
        var postSorted = CompilerUtil.SortAndDeduplicateDiagnostics([.. postErrors]);

        var errors = postSorted;
        if (postSorted.Length != preSorted.Length)
        {
            var longerErrors = postSorted;
            var shorterErrors = preSorted;
            if (preSorted.Length > postSorted.Length)
            {
                (longerErrors, shorterErrors) = (preSorted, postSorted);
            }
            var diag = AstUtil.NewCompilerDiagnostic(
                DiagnosticsUtil.NewAdHocMessage($"Pre-emit ({preSorted.Length}) and post-emit ({postSorted.Length}) diagnostic counts do not match! This can indicate that a semantic _error_ was added by the emit resolver - such an error may not be reflected on the command line or in the editor, but may be captured in a baseline here!"));
            diag = diag.AddRelatedInfo(AstUtil.NewCompilerDiagnostic(DiagnosticsUtil.NewAdHocMessage("The excess diagnostics are:")));
            foreach (var d in longerErrors)
            {
                bool matched = false;
                foreach (var d2 in shorterErrors)
                {
                    if (AstUtil.CompareDiagnostics(d, d2) == 0)
                    {
                        matched = true;
                        break;
                    }
                }
                if (!matched)
                {
                    diag = diag.AddRelatedInfo(d);
                }
            }
            errors = [.. shorterErrors, diag];
        }

        return newCompilationResult(host, recorder, harnessOptions.CurrentDirectory, config.CompilerOptions(), postProgram, emitResult, errors, harnessOptions);
    }

    /// <summary>Program.GetDeclarationDiagnostics; empty (and recorded) while the declarations transformer is a shim.</summary>
    private static Diagnostic[] getDeclarationDiagnostics(HarnessEnvironment env, ProgramLike program)
    {
        try
        {
            return program.GetDeclarationDiagnostics(env.Context, null) ?? [];
        }
        catch (Exception e) when (HarnessEnvironment.IsDeclarationsShim(e))
        {
            env.DeclarationsUnavailable = true;
            return [];
        }
    }

    /// <summary>Program.Emit; while the declarations transformer is a shim, a failed emit is rolled back and redone for
    /// JavaScript only (and recorded).</summary>
    private static EmitResult emit(HarnessEnvironment env, OutputRecorderFS recorder, ProgramLike program, EmitOptions options)
    {
        int mark = recorder.Mark();
        try
        {
            return program.Emit(env.Context, options);
        }
        catch (Exception e) when (HarnessEnvironment.IsDeclarationsShim(e))
        {
            env.DeclarationsUnavailable = true;
            recorder.ResetTo(mark);
            options.EmitOnly = EmitOnly.Js;
            return program.Emit(env.Context, options);
        }
    }

    /// <summary>harnessutil.go: getCheckerDiagnostics — the semantic and global diagnostics of program, querying the
    /// checker in the given order.</summary>
    private static Diagnostic[] getCheckerDiagnostics(HarnessEnvironment env, CompilerHost host, ParsedCommandLine config, ProgramLike program, string order)
    {
        var ctx = env.Context;
        var files = new List<SourceFile>();
        foreach (var file in program.GetSourceFiles())
        {
            if (!program.Program().SkipTypeChecking(file, false))
            {
                files.Add(file);
            }
        }
        var result = new List<Diagnostic>();
        switch (order)
        {
            case "":
            case "default":
                result.AddRange(program.GetSemanticDiagnostics(ctx, null) ?? []);
                result.AddRange(program.GetGlobalDiagnostics(ctx) ?? []);
                break;
            case "reverse":
                for (int i = files.Count - 1; i >= 0; i--)
                {
                    result.AddRange(program.GetSemanticDiagnostics(ctx, files[i]) ?? []);
                }
                result.AddRange(program.GetGlobalDiagnostics(ctx) ?? []);
                break;
            case "isolated":
                foreach (var file in files)
                {
                    var isolated = createProgram(env, host, config);
                    var isolatedFile = isolated.GetSourceFile(file.FileName());
                    result.AddRange(isolated.GetSemanticDiagnostics(ctx, isolatedFile) ?? []);
                    result.AddRange(isolated.GetGlobalDiagnostics(ctx) ?? []);
                }
                break;
            case "typesfirst":
                for (int i = files.Count - 1; i >= 0; i--)
                {
                    var (c, done) = program.Program().GetTypeCheckerForFile(ctx, files[i]);
                    try
                    {
                        queryNodes(c, files[i]);
                    }
                    finally
                    {
                        done();
                    }
                }
                result.AddRange(program.GetSemanticDiagnostics(ctx, null) ?? []);
                result.AddRange(program.GetGlobalDiagnostics(ctx) ?? []);
                break;
            case "editorfirst":
                EditorRequests.Make(ctx, program.Program(), files);
                result.AddRange(program.GetSemanticDiagnostics(ctx, null) ?? []);
                result.AddRange(program.GetGlobalDiagnostics(ctx) ?? []);
                break;
            default:
                throw new InvalidOperationException("unknown check order " + order);
        }
        return CompilerUtil.SortAndDeduplicateDiagnostics([.. result]);
    }

    /// <summary>harnessutil.go: emitInOrder — emits program, querying the checker in the given order.</summary>
    private static EmitResult emitInOrder(HarnessEnvironment env, CompilerHost host, OutputRecorderFS recorder, ParsedCommandLine config, ProgramLike program, string order)
    {
        var ctx = env.Context;
        var options = program.Options();
        if (order == "" || order == "default" || !options.OutFile.IsEmpty || options.NoEmitOnError.IsTrue())
        {
            // Emitting files separately would change what a bundle or an emit
            // blocked by errors contains.
            return emit(env, recorder, program, new EmitOptions());
        }
        var files = program.GetSourceFiles();
        if (order == "typesfirst")
        {
            for (int i = files.Length - 1; i >= 0; i--)
            {
                var file = files[i];
                if (program.Program().SkipTypeChecking(file, false))
                {
                    continue;
                }
                var (c, done) = program.Program().GetTypeCheckerForFile(ctx, file);
                try
                {
                    queryNodes(c, file);
                }
                finally
                {
                    done();
                }
            }
            return emit(env, recorder, program, new EmitOptions());
        }
        if (order == "editorfirst")
        {
            EditorRequests.Make(ctx, program.Program(), [.. Array.FindAll(files, file => !program.Program().SkipTypeChecking(file, false))]);
            return emit(env, recorder, program, new EmitOptions());
        }
        var result = new EmitResult();
        void emitFile(ProgramLike p, SourceFile file)
        {
            var r = emit(env, recorder, p, new EmitOptions { TargetSourceFiles = [file] });
            result.EmitSkipped = result.EmitSkipped || r.EmitSkipped;
            if (r.Diagnostics != null)
            {
                (result.Diagnostics ??= []).AddRange(r.Diagnostics);
            }
            if (r.EmittedFiles != null)
            {
                (result.EmittedFiles ??= []).AddRange(r.EmittedFiles);
            }
            if (r.SourceMaps != null)
            {
                (result.SourceMaps ??= []).AddRange(r.SourceMaps);
            }
        }
        switch (order)
        {
            case "reverse":
                for (int i = files.Length - 1; i >= 0; i--)
                {
                    emitFile(program, files[i]);
                }
                break;
            case "isolated":
                foreach (var file in files)
                {
                    var isolated = createProgram(env, host, config);
                    emitFile(isolated, isolated.GetSourceFile(file.FileName()));
                }
                break;
            default:
                throw new InvalidOperationException("unknown check order " + order);
        }
        result.Diagnostics = [.. CompilerUtil.SortAndDeduplicateDiagnostics(result.Diagnostics?.ToArray() ?? [])];
        return result;
    }

    /// <summary>harnessutil.go: queryNodes.</summary>
    private static void queryNodes(Checker c, SourceFile file)
    {
        var nodes = new List<Node>();
        bool visit(Node n)
        {
            if ((n.Flags & NodeFlags.Reparsed) == 0)
            {
                nodes.Add(n);
            }
            n.ForEachChild(visit);
            return false;
        }
        file.AsNode().ForEachChild(visit);
        for (int i = nodes.Count - 1; i >= 0; i--)
        {
            var n = nodes[i];
            if (AstUtil.IsExpressionNode(n) || n.Kind == Kind.Identifier || AstUtil.IsDeclarationName(n))
            {
                foreach (var kind in fuzzBasicQueryKinds(n))
                {
                    fuzzQueryResult(c, n, kind);
                }
            }
        }
    }

    private enum FuzzQueryKind
    {
        Type,
        Symbol,
        ContextualType,
        Signature,
    }

    /// <summary>checkorderfuzz.go: fuzzBasicQueryKinds (fuzzHasType inlined).</summary>
    private static List<FuzzQueryKind> fuzzBasicQueryKinds(Node node)
    {
        var kinds = new List<FuzzQueryKind>(8);
        if (!AstUtil.IsOmittedExpression(node))
        {
            kinds.Add(FuzzQueryKind.Type);
            if (AstUtil.IsExpression(node))
            {
                kinds.Add(FuzzQueryKind.ContextualType);
            }
        }
        kinds.Add(FuzzQueryKind.Symbol);
        if (AstUtil.IsCallLikeExpression(node))
        {
            kinds.Add(FuzzQueryKind.Signature);
        }
        return kinds;
    }

    /// <summary>checkorderfuzz.go: fuzzQueryResultWithIDs for the basic kinds (the text is only compared by the fuzzer,
    /// so the symbol-ID scrubbing of fuzzQueryResult is not needed here).</summary>
    private static string fuzzQueryResult(Checker c, Node node, FuzzQueryKind kind)
    {
        switch (kind)
        {
            case FuzzQueryKind.Type:
                return c.TypeToString(c.GetTypeAtLocation(node));
            case FuzzQueryKind.Symbol:
            {
                var symbol = c.GetSymbolAtLocation(node);
                if (symbol != null)
                {
                    return c.SymbolToString(symbol);
                }
                break;
            }
            case FuzzQueryKind.ContextualType:
            {
                var t = c.GetContextualType(node, ContextFlags.None);
                if (t != null)
                {
                    return c.TypeToString(t);
                }
                break;
            }
            case FuzzQueryKind.Signature:
            {
                var signature = c.GetResolvedSignature(node);
                if (signature != null)
                {
                    return c.SignatureToStringEx(signature, null, TypeFormatFlags.None, null);
                }
                break;
            }
        }
        return "";
    }

    /// <summary>harnessutil.go: createProgram / createProgramWithCheckers.</summary>
    private static ProgramLike createProgram(HarnessEnvironment env, CompilerHost host, ParsedCommandLine config)
    {
        var (program, err) = CompilerUtil.NewProgram(env.Context, new ProgramOptions
        {
            ProgramConfig = new ProgramConfig { Config = config, SingleThreaded = s_parallelPrograms ? Tristate.TSFalse : Tristate.TSTrue },
            ProgramHosts = new ProgramHosts { Host = host },
        });
        if (err != null)
        {
            throw new HarnessFatal(err.Message);
        }
        if (config.CompilerOptions().Incremental.IsTrue())
        {
            // incremental.NewProgram (with the old program read from .tsbuildinfo) is not ported.
            env.IncrementalUnavailable = true;
        }
        return program;
    }

    /// <summary>harnessutil.go: newCompilationResult.</summary>
    private static CompilationResult newCompilationResult(
        CompilerHost host,
        OutputRecorderFS fs,
        RootedDirectoryPath currentDirectory,
        CompilerOptions options,
        ProgramLike program,
        EmitResult result,
        Diagnostic[] diagnostics,
        HarnessOptions harnessOptions)
    {
        if (program != null)
        {
            options = program.Options();
        }
        var c = new CompilationResult
        {
            Diagnostics = diagnostics,
            Result = result,
            Program = program,
            Options = options,
            HarnessOptions = harnessOptions,
            Host = host,
            currentDirectory = currentDirectory,
        };
        if (fs != null && program != null)
        {
            // Corsa, unlike Strada, can use multiple threads for emit. As a result, the order of outputs is non-deterministic.
            // To make the order deterministic, we sort the outputs by the order of the inputs.
            var js = new OrderedMap<RootedFilePath, TestFile>();
            var dts = new OrderedMap<RootedFilePath, TestFile>();
            var maps = new OrderedMap<RootedFilePath, TestFile>();
            var outputPaths = new Dictionary<TestFile, RootedFilePath>(ReferenceEqualityComparer.Instance);
            foreach (var (path, document) in fs.RecordedOutputs())
            {
                outputPaths[document] = path;
                if (path.HasJSFileExtension() || path.HasJSONFileExtension())
                {
                    js.Set(path, document);
                }
                else if (path.IsDeclarationFile())
                {
                    dts.Set(path, document);
                }
                else if (path.ExtensionIs(".map"))
                {
                    maps.Set(path, document);
                }
            }

            // using the order from the inputs, populate the outputs
            foreach (var sourceFile in program.GetSourceFiles())
            {
                var fileName = sourceFile.FileName();
                string fileNameString = fileName.AsString();
                var input = new TestFile { UnitName = fileNameString, Content = sourceFile.Text() };
                c.inputs.Add(input);
                if (!fileName.IsDeclarationFile())
                {
                    string extname = OutputPathsUtil.GetOutputExtensionForFileName(fileName, options.Jsx);
                    var jsPath = c.getOutputPath(fileName, extname);
                    var dtsPath = c.getOutputPath(fileName, TsPathUtil.GetDeclarationEmitExtensionForPath(fileNameString));
                    var mapPath = c.getOutputPath(fileName, extname + ".map");
                    var outputs = new CompilationOutput
                    {
                        Inputs = [input],
                        JS = js.GetOrZero(jsPath),
                        DTS = dts.GetOrZero(dtsPath),
                        Map = maps.GetOrZero(mapPath),
                    };
                    c.inputsAndOutputs.Set(fileName, outputs);
                    if (outputs.JS != null)
                    {
                        c.inputsAndOutputs.Set(jsPath, outputs);
                        c.JS.Set(jsPath, outputs.JS);
                        js.Delete(jsPath);
                        c.outputs.Add(outputs.JS);
                    }
                    if (outputs.DTS != null)
                    {
                        c.inputsAndOutputs.Set(dtsPath, outputs);
                        c.DTS.Set(dtsPath, outputs.DTS);
                        dts.Delete(dtsPath);
                        c.outputs.Add(outputs.DTS);
                    }
                    if (outputs.Map != null)
                    {
                        c.inputsAndOutputs.Set(mapPath, outputs);
                        c.Maps.Set(mapPath, outputs.Map);
                        maps.Delete(mapPath);
                        c.outputs.Add(outputs.Map);
                    }
                }
            }

            // add any unhandled outputs, ordered by unit name
            foreach (var document in sortedByUnitName(js))
            {
                c.JS.Set(outputPaths[document], document);
            }
            foreach (var document in sortedByUnitName(dts))
            {
                c.DTS.Set(outputPaths[document], document);
            }
            foreach (var document in sortedByUnitName(maps))
            {
                c.Maps.Set(outputPaths[document], document);
            }
        }
        return c;
    }

    /// <summary>slices.SortedFunc(m.Values(), compareTestFiles).</summary>
    private static List<TestFile> sortedByUnitName(OrderedMap<RootedFilePath, TestFile> m)
    {
        var list = new List<TestFile>(m.Size());
        foreach (var v in m.Values())
        {
            list.Add(v);
        }
        GoSort.SortFunc(list, static (a, b) => StringUtil.CompareCodePoints(a.UnitName, b.UnitName));
        return list;
    }
}
