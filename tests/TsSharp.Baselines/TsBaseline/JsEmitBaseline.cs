// Ported from TypeScript v7.1.2: tsc/internal/testutil/tsbaseline/js_emit_baseline.go,
//   sourcemap_baseline.go, sourcemap_record_baseline.go, module_resolution_baseline.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using TsSharp.Ast;
using TsSharp.Baselines.Harness;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticWriter;
using TsSharp.OutputPathing;
using TsSharp.Parsing;
using TsSharp.SourceMap;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using static TsSharp.Baselines.TsBaseline.TsBaselineUtil;

namespace TsSharp.Baselines.TsBaseline;

/// <summary>Thrown where a tsbaseline function calls t.Fatal or panics (the baseline is not written).</summary>
public sealed class BaselineFatal(string message) : Exception(message);

public static class JsEmitBaseline
{
    /// <summary>js_emit_baseline.go: DoJSEmitBaseline. Returns the baseline text, or null for NoContent.</summary>
    public static string DoJSEmitBaseline(
        HarnessEnvironment env,
        string header,
        CompilerOptions options,
        CompilationResult result,
        List<TestFile> tsConfigFiles,
        List<TestFile> toBeCompiled,
        List<TestFile> otherFiles,
        HarnessOptions harnessSettings)
    {
        if (!options.NoEmit.IsTrue() && !options.EmitDeclarationOnly.IsTrue() && result.JS.Size() == 0 && result.Diagnostics.Length == 0)
        {
            throw new BaselineFatal("Expected at least one js file to be emitted or at least one error to be created.");
        }

        // check js output
        var tsCode = new StringBuilder();
        var tsSources = new List<TestFile>(otherFiles);
        tsSources.AddRange(toBeCompiled);
        tsCode.Append("//// [").Append(header).Append("] ////\r\n\r\n");
        for (int i = 0; i < tsSources.Count; i++)
        {
            var file = tsSources[i];
            tsCode.Append("//// [").Append(TsPathUtil.GetBaseFileName(file.UnitName)).Append("]\r\n");
            tsCode.Append(file.Content);
            if (i < tsSources.Count - 1)
            {
                tsCode.Append("\r\n");
            }
        }

        var jsCode = new StringBuilder();
        foreach (var file in result.JS.Values())
        {
            if (jsCode.Length > 0 && jsCode[^1] != '\n')
            {
                jsCode.Append("\r\n");
            }
            if (result.Diagnostics.Length == 0 && file.UnitName.EndsWith(TsPathUtil.ExtensionJson, StringComparison.Ordinal))
            {
                var fileName = TsPathUtil.ToRootedFilePath(file.UnitName, result.CurrentDirectory());
                var fileParseResult = ParserUtil.ParseSourceFile(new SourceFileParseOptions
                {
                    FileName = fileName,
                    PathKey = TsPathUtil.CaseSensitive.PathKey(fileName.AsPath()),
                }, file.Content, ScriptKind.JSON);
                var parseDiagnostics = fileParseResult.Diagnostics();
                if (parseDiagnostics is { Length: > 0 })
                {
                    jsCode.Append(ErrorBaseline.GetErrorBaseline([file], DiagnosticWriterUtil.WrapASTDiagnostics(parseDiagnostics), false));
                    continue;
                }
            }
            jsCode.Append(FileOutput(file, harnessSettings));
        }

        if (result.DTS.Size() > 0)
        {
            jsCode.Append("\r\n\r\n");
            foreach (var declFile in result.DTS.Values())
            {
                jsCode.Append(FileOutput(declFile, harnessSettings));
            }
        }

        var declFileContext = PrepareDeclarationCompilationContext(env, toBeCompiled, otherFiles, result, harnessSettings, options, "");
        var declFileCompilationResult = CompileDeclarationFiles(env, declFileContext, result.Symlinks);

        if (declFileCompilationResult != null && declFileCompilationResult.DeclResult.Diagnostics.Length > 0)
        {
            jsCode.Append("\r\n\r\n//// [DtsFileErrors]\r\n");
            jsCode.Append("\r\n\r\n");
            var files = new List<TestFile>(tsConfigFiles);
            files.AddRange(declFileCompilationResult.DeclInputFiles);
            files.AddRange(declFileCompilationResult.DeclOtherFiles);
            jsCode.Append(ErrorBaseline.GetErrorBaseline(files, DiagnosticWriterUtil.WrapASTDiagnostics(declFileCompilationResult.DeclResult.Diagnostics), false));
        }

        if (!options.NoCheck.IsTrue() && !options.NoEmit.IsTrue())
        {
            var testConfig = new Dictionary<string, string>(StringComparer.Ordinal) { ["noCheck"] = "true" };
            var withoutChecking = result.Repeat(testConfig);
            void compareResultFileSets(OrderedMap<RootedFilePath, TestFile> a, OrderedMap<RootedFilePath, TestFile> b)
            {
                foreach (var (key, doc) in a.Entries())
                {
                    var original = b.GetOrZero(key);
                    if (original == null)
                    {
                        jsCode.Append("\r\n\r\n!!!! File ");
                        jsCode.Append(RemoveTestPathPrefixes(doc.UnitName, false));
                        jsCode.Append(" missing from original emit, but present in noCheck emit\r\n");
                        jsCode.Append(FileOutput(doc, harnessSettings));
                    }
                    else if (original.Content != doc.Content)
                    {
                        jsCode.Append("\r\n\r\n!!!! File ");
                        jsCode.Append(RemoveTestPathPrefixes(doc.UnitName, false));
                        jsCode.Append(" differs from original emit in noCheck emit\r\n");
                        string fileName = harnessSettings.FullEmitPaths
                            ? RemoveTestPathPrefixes(doc.UnitName, false)
                            : TsPathUtil.GetBaseFileName(doc.UnitName);
                        jsCode.Append("//// [").Append(fileName).Append("]\r\n");
                        jsCode.Append(Patience.DiffText("Expected\tThe full check baseline", "Actual\twith noCheck set", original.Content, doc.Content));
                    }
                }
            }
            compareResultFileSets(withoutChecking.DTS, result.DTS);
            compareResultFileSets(withoutChecking.JS, result.JS);
        }

        if (jsCode.Length > 0)
        {
            return tsCode.ToString() + "\r\n\r\n" + jsCode.ToString();
        }
        return null;
    }

    /// <summary>js_emit_baseline.go: fileOutput.</summary>
    internal static string FileOutput(TestFile file, HarnessOptions settings)
    {
        string fileName = settings.FullEmitPaths
            ? RemoveTestPathPrefixes(file.UnitName, false)
            : TsPathUtil.GetBaseFileName(file.UnitName);
        return "//// [" + fileName + "]\r\n" + file.Content;
    }

    private sealed class DeclarationCompilationContext
    {
        public List<TestFile> DeclInputFiles;
        public List<TestFile> DeclOtherFiles;
        public HarnessOptions HarnessSettings;
        public CompilerOptions Options;
        public RootedDirectoryPath CurrentDirectory;
        public ParsedCommandLine Config;
    }

    private static DeclarationCompilationContext PrepareDeclarationCompilationContext(
        HarnessEnvironment env,
        List<TestFile> inputFiles,
        List<TestFile> otherFiles,
        CompilationResult result,
        HarnessOptions harnessSettings,
        CompilerOptions options,
        string currentDirectory)
    {
        // (Port: while the declarations transformer is a shim there are no .d.ts outputs to check.)
        if (options.Declaration.IsTrue() && result.Diagnostics.Length == 0 && !env.DeclarationsUnavailable)
        {
            if (options.EmitDeclarationOnly.IsTrue())
            {
                if (result.JS.Size() > 0)
                {
                    throw new BaselineFatal("Only declaration files should be generated when emitDeclarationOnly:true");
                }
                if (result.DTS.Size() == 0 && !options.NoEmit.IsTrue())
                {
                    throw new BaselineFatal("Expected at least one declaration file to be emitted when emitDeclarationOnly:true and no errors were generated");
                }
            }
            else if (!Array.Exists(result.Program.GetSourceFiles(), static file => file.ContentMapper() != "") &&
                     result.DTS.Size() != result.GetNumberOfJSFiles(false))
            {
                throw new BaselineFatal("There were no errors and declFiles generated did not match number of js files generated");
            }
        }

        var declInputFiles = new List<TestFile>();
        var declOtherFiles = new List<TestFile>();

        static TestFile findUnit(string fileName, List<TestFile> units)
        {
            foreach (var unit in units)
            {
                if (unit.UnitName == fileName)
                {
                    return unit;
                }
            }
            return null;
        }

        TestFile findResultCodeFile(string fileName)
        {
            var sourceFile = result.Program.GetSourceFile(TsPathUtil.ToRootedFilePath(fileName, result.CurrentDirectory()));
            if (sourceFile == null)
            {
                throw new BaselineFatal("Program has no source file with name '" + fileName + "'");
            }
            // Is this file going to be emitted separately
            var sourceFileName = sourceFile.FileName();
            if (!options.OutDir.IsEmpty)
            {
                var (relativePath, ok) = result.Host.FS().CaseSensitivity().RelativePathFromDirectory(result.Program.CommonSourceDirectory(), sourceFileName);
                if (ok)
                {
                    sourceFileName = options.OutDir.ResolveRelativeFile(relativePath);
                }
            }
            var dTsFileName = OutputPathsUtil.ChangeToDeclarationExtension(sourceFileName, result.Program.Program());
            return result.DTS.GetOrZero(dTsFileName);
        }

        void addDtsFile(TestFile file, List<TestFile> dtsFiles)
        {
            if (TsPathUtil.IsDeclarationFileName(file.UnitName) || TsPathUtil.HasJSONFileExtension(file.UnitName))
            {
                dtsFiles.Add(file);
            }
            else
            {
                var sourceFile = result.Program.GetSourceFile(TsPathUtil.ToRootedFilePath(file.UnitName, result.CurrentDirectory()));
                if (sourceFile != null &&
                    (TsPathUtil.HasTSFileExtension(file.UnitName) || (TsPathUtil.HasJSFileExtension(file.UnitName) && options.GetAllowJS()) || sourceFile.ContentMapper() != ""))
                {
                    var declFile = findResultCodeFile(file.UnitName);
                    if (declFile != null && findUnit(declFile.UnitName, declInputFiles) == null && findUnit(declFile.UnitName, declOtherFiles) == null)
                    {
                        dtsFiles.Add(new TestFile
                        {
                            UnitName = declFile.UnitName,
                            Content = declFile.Content.StartsWith('\uFEFF') ? declFile.Content[1..] : declFile.Content,
                        });
                    }
                }
            }
        }

        // if the .d.ts is non-empty, confirm it compiles correctly as well
        if (options.Declaration.IsTrue() && result.Diagnostics.Length == 0 && result.DTS.Size() > 0)
        {
            var declarationCurrentDirectory = harnessSettings.CurrentDirectory;
            if (currentDirectory != "")
            {
                declarationCurrentDirectory = TsPathUtil.ToRootedDirectoryPath(currentDirectory, harnessSettings.CurrentDirectory);
            }
            foreach (var file in inputFiles)
            {
                addDtsFile(file, declInputFiles);
            }
            foreach (var file in otherFiles)
            {
                addDtsFile(file, declOtherFiles);
            }
            return new DeclarationCompilationContext
            {
                DeclInputFiles = declInputFiles,
                DeclOtherFiles = declOtherFiles,
                HarnessSettings = harnessSettings,
                Options = options,
                CurrentDirectory = declarationCurrentDirectory,
                Config = result.Program.Program().CommandLine(),
            };
        }
        return null;
    }

    private sealed class DeclarationCompilationResult
    {
        public List<TestFile> DeclInputFiles;
        public List<TestFile> DeclOtherFiles;
        public CompilationResult DeclResult;
    }

    private static DeclarationCompilationResult CompileDeclarationFiles(HarnessEnvironment env, DeclarationCompilationContext context, Dictionary<string, string> symlinks)
    {
        if (context == null)
        {
            return null;
        }
        ParsedCommandLine tsconfig = null;
        if (context.Config != null && context.Config.ConfigFile != null)
        {
            tsconfig = new ParsedCommandLine
            {
                ParsedConfig = new ParsedOptions { ContentMappers = context.Config.ContentMappers() },
                ConfigFile = context.Config.ConfigFile,
            };
        }
        var declFileCompilationResult = ProgramBuilder.CompileFilesEx(env,
            context.DeclInputFiles,
            context.DeclOtherFiles,
            context.HarnessSettings,
            context.Options,
            context.CurrentDirectory,
            symlinks,
            tsconfig);
        return new DeclarationCompilationResult
        {
            DeclInputFiles = context.DeclInputFiles,
            DeclOtherFiles = context.DeclOtherFiles,
            DeclResult = declFileCompilationResult,
        };
    }
}

public static class SourceMapBaselines
{
    /// <summary>sourcemap_baseline.go: DoSourcemapBaseline. Returns (applicable, text); text null means NoContent.</summary>
    public static (bool ran, string text) DoSourcemapBaseline(HarnessEnvironment env, CompilerOptions options, CompilationResult result, HarnessOptions harnessSettings)
    {
        bool declMaps = options.GetAreDeclarationMapsEnabled();
        if (options.InlineSourceMap.IsTrue())
        {
            if (result.Maps.Size() > 0 && !declMaps)
            {
                throw new BaselineFatal("No sourcemap files should be generated if inlineSourceMaps was set.");
            }
            return (false, null);
        }
        if (options.SourceMap.IsTrue() || declMaps)
        {
            int expectedMapCount = 0;
            if (options.SourceMap.IsTrue())
            {
                expectedMapCount += result.GetNumberOfJSFiles(false);
            }
            if (declMaps)
            {
                expectedMapCount += result.DTS.Size();
            }
            // (Port: without declaration emit the declaration maps are missing.)
            if (result.Maps.Size() != expectedMapCount && !env.DeclarationsUnavailable)
            {
                throw new BaselineFatal("Number of sourcemap files should be same as js files.");
            }

            string sourceMapCode;
            if (options.NoEmitOnError.IsTrue() && result.Diagnostics.Length != 0 || result.Maps.Size() == 0)
            {
                sourceMapCode = null;
            }
            else
            {
                var sourceMapCodeBuilder = new StringBuilder();
                foreach (var sourceMap in result.Maps.Values())
                {
                    if (sourceMapCodeBuilder.Length > 0)
                    {
                        sourceMapCodeBuilder.Append("\r\n");
                    }
                    sourceMapCodeBuilder.Append(JsEmitBaseline.FileOutput(sourceMap, harnessSettings));
                    if (!options.InlineSourceMap.IsTrue())
                    {
                        sourceMapCodeBuilder.Append(CreateSourceMapPreviewLink(sourceMap, result));
                    }
                }
                sourceMapCode = sourceMapCodeBuilder.ToString();
            }
            return (true, sourceMapCode);
        }
        return (false, null);
    }

    private static string CreateSourceMapPreviewLink(TestFile sourceMap, CompilationResult result)
    {
        if (!SourceMapJson.TryUnmarshal(sourceMap.Content, out RawSourceMap sourcemapJSON))
        {
            throw new BaselineFatal("invalid source map JSON: " + sourceMap.UnitName);
        }

        TestFile outputJSFile = result.Outputs().Find(td => td.UnitName.EndsWith(sourcemapJSON.File, StringComparison.Ordinal));
        // !!! Strada uses a fallible approach to associating inputs and outputs derived from a source map output.
        if (outputJSFile == null)
        {
            return "";
        }

        var sources = sourcemapJSON.Sources ?? [];
        var sourceTDs = new List<TestFile>(sources.Length);
        foreach (string s in sources)
        {
            var sourceFile = result.Inputs().Find(td => td.UnitName.EndsWith(s, StringComparison.Ordinal));
            if (sourceFile != null)
            {
                var programSource = result.Program.GetSourceFile(TsPathUtil.ToRootedFilePath(sourceFile.UnitName, result.CurrentDirectory()));
                if (programSource != null)
                {
                    sourceTDs.Add(new TestFile { UnitName = sourceFile.UnitName, Content = programSource.OriginalText() });
                    continue;
                }
            }
            sourceTDs.Add(sourceFile);
        }
        if (sourceTDs.Contains(null))
        {
            return "";
        }

        var hash = new StringBuilder();
        hash.Append("\n//// https://sokra.github.io/source-map-visualization#base64,");
        hash.Append(Base64EncodeChunk(outputJSFile.Content));
        hash.Append(',');
        hash.Append(Base64EncodeChunk(sourceMap.Content));
        foreach (var td in sourceTDs)
        {
            hash.Append(',');
            hash.Append(Base64EncodeChunk(td.Content));
        }
        hash.Append('\n');
        return hash.ToString();
    }

    /// <summary>url.QueryUnescape(url.QueryEscape(s)) is the identity; then base64 of the UTF-8 bytes.</summary>
    private static string Base64EncodeChunk(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));

    /// <summary>sourcemap_record_baseline.go: DoSourcemapRecordBaseline (null = NoContent).</summary>
    public static string DoSourcemapRecordBaseline(CompilerOptions options, CompilationResult result)
    {
        string actual = null;
        if (options.SourceMap.IsTrue() || options.InlineSourceMap.IsTrue() || options.DeclarationMap.IsTrue())
        {
            string record = RemoveTestPathPrefixes(SourceMapRecord.GetSourceMapRecord(result), false);
            if (!(options.NoEmitOnError.IsTrue() && result.Diagnostics.Length > 0) && record.Length > 0)
            {
                actual = record;
            }
        }
        return actual;
    }

    /// <summary>module_resolution_baseline.go: DoModuleResolutionBaseline (null = NoContent).</summary>
    public static string DoModuleResolutionBaseline(string trace) => trace != "" ? trace : null;
}
