// Ported from TypeScript v7.1.2: tsc/internal/transpile/transpile.go, fs.go and options_generated.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Transpiling;

public sealed class TranspileOptions
{
    /// <summary>The options to start from; some are always overridden, see <see cref="Transpiler"/>. They are not changed.</summary>
    public CompilerOptions? CompilerOptions { get; init; }

    /// <summary>
    /// The name of the input file, which only matters if the text relies on what its extension or path implies. By default
    /// "module.ts", or "module.tsx" if the options have jsx.
    /// </summary>
    public string FileName { get; init; } = "";

    /// <summary>
    /// Whether to report syntactic diagnostics and those of the options. The ones of the emit (such as those of isolated
    /// declarations) are always reported.
    /// </summary>
    public bool ReportDiagnostics { get; init; }
}

public sealed class TranspileOutput
{
    public string OutputText { get; internal set; } = "";
    public List<Diagnostic> Diagnostics { get; } = [];
    public string SourceMapText { get; internal set; } = "";
}

/// <summary>Emits the JavaScript or the declarations of a single file, without any other file.</summary>
public static class Transpiler
{
    /// <summary>The synthetic directory of the input file, and the one of the library that declaration emit needs.</summary>
    private static readonly RootedDirectoryPath s_inputDirectory = TsPathUtil.RootedDirectoryPathFromNormalized("/");
    private static readonly RootedDirectoryPath s_libDirectory = TsPathUtil.RootedDirectoryPathFromNormalized("/lib");

    /// <summary>
    /// Declaration emit works without a lib, but some local inferences do not without a minimal one: the checker takes what
    /// is not defined here for <c>any</c>, and late-bound names of symbols need at least a part of <c>Symbol</c>.
    /// </summary>
    private const string BarebonesLibContent = """
        interface Boolean {}
        interface Function {}
        interface CallableFunction {}
        interface NewableFunction {}
        interface IArguments {}
        interface Number {}
        interface Object {}
        interface RegExp {}
        interface String {}
        interface Array<T> { length: number; [n: number]: T; }
        interface SymbolConstructor {
            (desc?: string | number): symbol;
            for(name: string): symbol;
            readonly toStringTag: symbol;
        }
        declare var Symbol: SymbolConstructor;
        interface Symbol {
            readonly [Symbol.toStringTag]: string;
        }
        """;

    /// <summary>
    /// Transpiles the text of a file to JavaScript. Always: isolatedModules (unless verbatimModuleSyntax makes that
    /// redundant), noCheck, noResolve and noLib, and no declarations.
    /// </summary>
    /// <returns>Null if the context was cancelled.</returns>
    public static TranspileOutput? TranspileModule(Context ctx, string input, TranspileOptions options) => Transpile(ctx, input, options, declaration: false);

    /// <summary>
    /// Creates the declaration file of the text of a file, which may differ from the one of a program with all files.
    /// Always: isolatedModules (unless verbatimModuleSyntax makes that redundant), noCheck, noResolve, declaration,
    /// emitDeclarationOnly and isolatedDeclarations.
    /// </summary>
    /// <returns>Null if the context was cancelled.</returns>
    public static TranspileOutput? TranspileDeclaration(Context ctx, string input, TranspileOptions options) => Transpile(ctx, input, options, declaration: true);

    private static TranspileOutput? Transpile(Context ctx, string input, TranspileOptions options, bool declaration)
    {
        CompilerOptions compilerOptions = options.CompilerOptions?.Clone() ?? new CompilerOptions();
        SetOptions(compilerOptions, declaration);

        string name = options.FileName != "" ? options.FileName : compilerOptions.Jsx != JsxEmit.None ? "module.tsx" : "module.ts";
        RootedFilePath inputFileName = TsPathUtil.ToRootedFilePath(name, s_inputDirectory);
        var files = new Dictionary<RootedFilePath, string> { [inputFileName] = input };
        if (declaration)
        {
            files[s_libDirectory.ResolveFile(TsOptionsUtil.GetDefaultLibFileName(compilerOptions))] = BarebonesLibContent.ReplaceLineEndings("\n");
        }
        var fs = new TranspileFS(files);
        (Program program, Exception? err) = CompilerUtil.NewProgram(ctx, new ProgramOptions
        {
            Config = TsOptionsUtil.NewParsedCommandLine(compilerOptions, [inputFileName], null, s_inputDirectory, fs.CaseSensitivity()),
            Host = CompilerUtil.NewCompilerHost(fs, s_libDirectory, null!, null!, null!),
            SingleThreaded = Tristate.TSTrue,
            SkipModuleResolution = true,
        });
        if (err is not null)
        {
            return null;
        }

        var output = new TranspileOutput();
        if (options.ReportDiagnostics)
        {
            output.Diagnostics.AddRange(program.GetSyntacticDiagnostics(ctx, program.GetSourceFile(inputFileName)) ?? []);
            output.Diagnostics.AddRange(program.GetConfigFileParsingDiagnostics() ?? []);
            output.Diagnostics.AddRange(program.GetProgramDiagnostics() ?? []);
        }
        bool hasOutput = false;
        bool hasSourceMap = false;
        EmitResult? result = program.Emit(ctx, new EmitOptions
        {
            EmitOnly = declaration ? EmitOnly.Dts : EmitOnly.All,
            ForceEmit = declaration,
            WriteFile = (fileName, text, _) =>
            {
                if (fileName.ExtensionIs(".map"))
                {
                    Debug.Assert(!hasSourceMap, "Unexpected multiple source map outputs, file: " + fileName.AsString());
                    output.SourceMapText = text;
                    hasSourceMap = true;
                }
                else
                {
                    Debug.Assert(!hasOutput, "Unexpected multiple outputs, file: " + fileName.AsString());
                    output.OutputText = text;
                    hasOutput = true;
                }
                return null!;
            },
        });
        if (result is null)
        {
            return null;
        }
        output.Diagnostics.AddRange(result.Diagnostics ?? []);
        Debug.Assert(hasOutput, "Output generation failed");
        return output;
    }

    /// <summary>Go: <c>setOptionsForTranspile</c>, which its tools/scripts/tsc/generate-options.ts generates.</summary>
    internal static void SetOptions(CompilerOptions options, bool declaration)
    {
        Tristate isDeclaration = declaration ? Tristate.TSTrue : Tristate.TSFalse;
        options.AllowImportingTsExtensions = Tristate.TSUnknown;
        options.AllowNonTsExtensions = Tristate.TSTrue;
        options.Composite = Tristate.TSUnknown;
        options.EmitDeclarationOnly = declaration ? Tristate.TSTrue : Tristate.TSUnknown;
        options.Declaration = isDeclaration;
        options.DeclarationDir = default;
        if (!declaration)
        {
            options.DeclarationMap = Tristate.TSFalse;
        }
        if (!options.VerbatimModuleSyntax.IsTrue())
        {
            options.IsolatedModules = Tristate.TSTrue;
        }
        options.IsolatedDeclarations = isDeclaration;
        options.Incremental = Tristate.TSUnknown;
        options.Lib = null;
        options.NoEmit = Tristate.TSUnknown;
        options.NoCheck = Tristate.TSTrue;
        options.NoLib = declaration ? Tristate.TSFalse : Tristate.TSTrue;
        options.NoEmitOnError = Tristate.TSUnknown;
        options.NoResolve = Tristate.TSTrue;
        options.Paths = null;
        options.RootDirs = null;
        options.SuppressOutputPathCheck = Tristate.TSTrue;
        options.TsBuildInfoFile = default;
        options.Types = null;
        options.OutFile = default;
    }
}

/// <summary>Has the input file, and the library for declarations. Whatever else is asked for is an error in the program.</summary>
internal sealed class TranspileFS(Dictionary<RootedFilePath, string> files) : IFS
{
    private static InvalidOperationException Unexpected(string what, string path) => new($"unexpected {what} \"{path}\"");

    public CaseSensitivity CaseSensitivity() => TsPath.CaseSensitivity.CaseSensitive;

    public bool FileExists(RootedFilePath path) => files.ContainsKey(path) ? true : throw Unexpected("file existence check for", path.AsString());

    public (string contents, bool ok) ReadFile(RootedFilePath path) => files.TryGetValue(path, out string? text) ? (text, true) : throw Unexpected("file read for", path.AsString());

    public bool DirectoryExists(RootedDirectoryPath path) => throw Unexpected("directory existence check for", path.AsString());

    public RootedPath Realpath(RootedPath path) => throw Unexpected("realpath request for", path.AsString());

    public Exception? WriteFile(RootedFilePath path, string data) => throw Unexpected("file write to", path.AsString());

    public Exception? AppendFile(RootedFilePath path, string data) => throw Unexpected("file write to", path.AsString());

    public Exception? Remove(RootedPath path) => throw Unexpected("removal of", path.AsString());

    public Exception? Chtimes(RootedPath path, DateTime aTime, DateTime mTime) => throw Unexpected("change of times of", path.AsString());

    public Entries GetAccessibleEntries(RootedDirectoryPath path) => throw Unexpected("directory listing of", path.AsString());

    public IFileInfo? Stat(RootedPath path) => throw Unexpected("stat of", path.AsString());
}
