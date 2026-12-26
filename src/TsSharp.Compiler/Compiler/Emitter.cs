// Ported from TypeScript v7.1.2: tsc/internal/compiler/Emitter.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Binding;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.EventTracing;
using TsSharp.OutputPathing;
using TsSharp.Printing;
using TsSharp.SourceMap;
using TsSharp.Transformers;
using TsSharp.Transformers.Declarations;
using TsSharp.Transformers.EsTransforms;
using TsSharp.Transformers.Inliners;
using TsSharp.Transformers.JsxTransforms;
using TsSharp.Transformers.ModuleTransforms;
using TsSharp.Transformers.TsTransforms;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Diagnostic = TsSharp.Ast.Diagnostic;
using OutputPaths = TsSharp.OutputPathing.OutputPaths;

namespace TsSharp.Compiling;

/// <summary>Go: <c>compiler.EmitOnly</c>.</summary>
public enum EmitOnly : byte
{
    All = 0, // Go: EmitAll
    Js = 1,
    Dts = 2,
    BuilderSignature = 3,
}

/// <summary>Go: <c>compiler.declarationTransformer</c>.</summary>
internal interface declarationTransformer
{
    SourceFile TransformSourceFile(SourceFile sourceFile);
    Diagnostic[] GetDiagnostics();
}

/// <summary>Adapts the declarations package's transformers to <see cref="declarationTransformer"/> (Go: structural typing).</summary>
internal sealed class declarationTransformerAdapter(Func<SourceFile, SourceFile> transform, Func<Diagnostic[]> getDiagnostics) : declarationTransformer
{
    public SourceFile TransformSourceFile(SourceFile sourceFile) => transform(sourceFile);

    public Diagnostic[] GetDiagnostics() => getDiagnostics();
}

/// <summary>Go: <c>compiler.Emitter</c>.</summary>
internal sealed class Emitter
{
    internal EmitHost host;
    internal EmitOnly emitOnly;
    internal readonly DiagnosticsCollection emitterDiagnostics = new();
    internal EmitTextWriter writer;
    internal OutputPaths paths;
    internal SourceFile sourceFile;
    internal EmitResult emitResult = new();
    internal bool forceEmit;
    internal WriteFile writeFile;
    internal Tracing tr;
    internal List<Action> prints;
    private EmitContext emitContext;

    /// <summary>
    /// Go: <c>(*Emitter).transform</c> — runs the JS and declaration transformers for the file, the part of emit that
    /// uses the checker. print prints and writes what transform produced.
    /// </summary>
    internal void transform()
    {
        Action traceDone = tr?.Push(Phase.Emit, "emit", new Dictionary<string, object> { ["path"] = sourceFile.PathKey().AsString() }, true);
        try
        {
            emitContext = PrinterUtil.NewEmitContext();
            var emitResolver = host.NewEmitResolver(emitContext);
            emitJSFile(emitResolver, sourceFile, paths.JsFilePath(), paths.SourceMapFilePath());
            emitDeclarationFile(emitResolver, sourceFile, paths.DeclarationFilePath(), paths.DeclarationMapPath());
        }
        finally
        {
            traceDone?.Invoke();
        }
    }

    /// <summary>
    /// Go: <c>(*Emitter).print</c> — prints and writes the outputs transformed by transform. It must not use the
    /// checker, which may be in use by another file by then.
    /// </summary>
    internal void print()
    {
        Action traceDone = tr?.Push(Phase.Emit, "emitPrint", new Dictionary<string, object> { ["path"] = sourceFile.PathKey().AsString() }, true);
        try
        {
            foreach (var p in prints ?? [])
            {
                p();
            }
            prints = null;
            emitContext?.Release();
            emitContext = null;
            emitResult.Diagnostics = new List<Diagnostic>(emitterDiagnostics.GetDiagnostics() ?? []);
        }
        finally
        {
            traceDone?.Invoke();
        }
    }

    /// <summary>Go: <c>(*Emitter).getDeclarationTransformers</c>.</summary>
    internal declarationTransformer[] getDeclarationTransformers(EmitResolver emitResolver, SourceFile sourceFile, RootedFilePath declarationFilePath)
    {
        bool forceDtsEmit = emitOnly == EmitOnly.BuilderSignature || forceEmit && emitOnly == EmitOnly.Dts;
        var declarations = DeclarationsUtil.NewDeclarationTransformer(host, emitResolver, host.Options(), declarationFilePath);
        var supplemental = DeclarationsUtil.NewSupplementalReferencesTransformer(host, sourceFile, declarationFilePath, forceDtsEmit);
        return
        [
            new declarationTransformerAdapter(declarations.TransformSourceFile, declarations.GetDiagnostics),
            new declarationTransformerAdapter(supplemental.TransformSourceFile, supplemental.GetDiagnostics),
        ];
    }

    /// <summary>Go: <c>(*Emitter).runScriptTransformers</c>.</summary>
    internal SourceFile runScriptTransformers(EmitResolver emitResolver, SourceFile sourceFile)
    {
        Action traceDone = tr?.Push(Phase.Emit, "transformNodes", new Dictionary<string, object> { ["path"] = sourceFile.PathKey().AsString() }, false);
        try
        {
            foreach (var transformer in CompilerUtil.getScriptTransformers(emitResolver, host, sourceFile))
            {
                sourceFile = transformer.TransformSourceFile(sourceFile);
            }
            return sourceFile;
        }
        finally
        {
            traceDone?.Invoke();
        }
    }

    /// <summary>Go: <c>(*Emitter).runDeclarationTransformers</c>.</summary>
    internal (SourceFile sourceFile, List<Diagnostic> diags) runDeclarationTransformers(EmitResolver emitResolver, SourceFile sourceFile, RootedFilePath declarationFilePath, RootedFilePath declarationMapPath)
    {
        Action traceDone = tr?.Push(Phase.Emit, "transformNodes", new Dictionary<string, object> { ["path"] = sourceFile.PathKey().AsString() }, false);
        try
        {
            List<Diagnostic> diags = null;
            foreach (var transformer in getDeclarationTransformers(emitResolver, sourceFile, declarationFilePath))
            {
                sourceFile = transformer.TransformSourceFile(sourceFile);
                var d = transformer.GetDiagnostics();
                if (d != null)
                {
                    (diags ??= []).AddRange(d);
                }
            }
            return (sourceFile, diags);
        }
        finally
        {
            traceDone?.Invoke();
        }
    }

    /// <summary>Go: <c>(*Emitter).emitJSFile</c>.</summary>
    internal void emitJSFile(EmitResolver emitResolver, SourceFile sourceFile, RootedFilePath jsFilePath, RootedFilePath sourceMapFilePath)
    {
        var emitContext = emitResolver.EmitContext();
        var options = host.Options();

        if (sourceFile == null || emitOnly != EmitOnly.All && emitOnly != EmitOnly.Js || jsFilePath.IsEmpty)
        {
            return;
        }

        if (!forceEmit && (options.NoEmit == Tristate.TSTrue || host.IsEmitBlocked(jsFilePath)))
        {
            emitResult.EmitSkipped = true;
            return;
        }

        Action traceDone = tr?.Push(Phase.Emit, "emitJsFileOrBundle", new Dictionary<string, object> { ["jsFilePath"] = jsFilePath }, true);
        try
        {
            sourceFile = runScriptTransformers(emitResolver, sourceFile);

            var printerOptions = new PrinterOptions
            {
                RemoveComments = options.RemoveComments.IsTrue(),
                NewLine = options.NewLine,
                NoEmitHelpers = options.NoEmitHelpers.IsTrue(),
                SourceMap = options.SourceMap.IsTrue(),
                InlineSourceMap = options.InlineSourceMap.IsTrue(),
                InlineSources = options.InlineSources.IsTrue(),
                Target = options.Target,
                // !!!
            };

            // create a printer to print the nodes
            var printer = PrinterUtil.NewPrinter(printerOptions, new PrintHandlers
            {
                // !!!
            }, emitContext);

            var transformed = sourceFile;
            (prints ??= []).Add(() =>
            {
                printSourceFile(emitContext, jsFilePath, sourceMapFilePath, transformed, printer, options, CompilerUtil.shouldEmitSourceMaps(options, transformed));
            });
        }
        finally
        {
            traceDone?.Invoke();
        }
    }

    /// <summary>Go: <c>(*Emitter).emitDeclarationFile</c>.</summary>
    internal void emitDeclarationFile(EmitResolver emitResolver, SourceFile sourceFile, RootedFilePath declarationFilePath, RootedFilePath declarationMapPath)
    {
        var emitContext = emitResolver.EmitContext();
        var options = host.Options();

        if (sourceFile == null || emitOnly == EmitOnly.Js || declarationFilePath.IsEmpty)
        {
            return;
        }
        bool emitDeclarationMap = emitOnly != EmitOnly.BuilderSignature && options.DeclarationMap.IsTrue();
        var contentMappedSource = sourceFile;

        Action traceDone = tr?.Push(Phase.Emit, "emitDeclarationFileOrBundle", new Dictionary<string, object> { ["declarationFilePath"] = declarationFilePath }, true);
        try
        {
            var (transformed, diags) = runDeclarationTransformers(emitResolver, sourceFile, declarationFilePath, declarationMapPath);
            sourceFile = transformed;

            foreach (var elem in diags ?? [])
            {
                // Add declaration transform diagnostics to emit diagnostics
                emitterDiagnostics.Add(elem);
            }

            if (!forceEmit && emitOnly != EmitOnly.BuilderSignature && (options.NoEmit == Tristate.TSTrue || host.IsEmitBlocked(declarationFilePath)))
            {
                emitResult.EmitSkipped = true;
                return;
            }

            bool declBlocked = diags is { Count: > 0 } && !forceEmit && emitOnly != EmitOnly.BuilderSignature;
            if (declBlocked)
            {
                emitResult.EmitSkipped = true;
                return;
            }

            var printerOptions = new PrinterOptions
            {
                RemoveComments = options.RemoveComments.IsTrue(),
                NewLine = options.NewLine,
                NoEmitHelpers = true,
                // Module: 			   options.Module, // NYI
                // ModuleResolution:   options.ModuleResolution, // NYI
                Target = options.GetEmitScriptTarget(),
                SourceMap = emitDeclarationMap,
                InlineSourceMap = options.InlineSourceMap.IsTrue(),
                // InlineSources:       options.InlineSources.IsTrue(), // ignored, per strada
                // ExtendedDiagnostics: options.ExtendedDiagnostics.IsTrue(), // NYI
                OnlyPrintJSDocStyle = true,
                OmitBraceSourceMapPositions = true,
            };

            // create a printer to print the nodes
            var printHandlers = new PrintHandlers();
            var spanMap = contentMappedSource.SpanMap();
            if (emitDeclarationMap && spanMap != null)
            {
                var originalSource = CompilerUtil.newDeclarationMapSource(contentMappedSource);
                printHandlers.MapSourcePosition = (source, pos) =>
                {
                    if (source.FileName() != contentMappedSource.FileName())
                    {
                        return (source, pos, true);
                    }
                    var (mapped, ok) = TsSharp.SpanMapping.SpanMapVirtualExtensions.VirtualToOriginalPositionExact(spanMap, pos);
                    if (!ok)
                    {
                        return (null, 0, false);
                    }
                    return (originalSource, mapped, true);
                };
            }
            var printer = PrinterUtil.NewPrinter(printerOptions, printHandlers, emitContext);
            printer.WritesDeclarations = true;

            var declarationMapOptions = new CompilerOptions
            {
                SourceMap = emitDeclarationMap ? Tristate.TSTrue : Tristate.TSFalse,
                SourceRoot = options.SourceRoot,
                MapRoot = options.MapRoot,
                // Explicitly do not pass through either inline option.
            };
            var output = sourceFile;
            (prints ??= []).Add(() =>
            {
                printSourceFile(emitContext, declarationFilePath, declarationMapPath, output, printer, declarationMapOptions, CompilerUtil.shouldEmitSourceMaps(declarationMapOptions, output));
            });
        }
        finally
        {
            traceDone?.Invoke();
        }
    }

    /// <summary>Go: <c>(*Emitter).printSourceFile</c>.</summary>
    internal void printSourceFile(EmitContext emitContext, RootedFilePath jsFilePath, RootedFilePath sourceMapFilePath, SourceFile sourceFile, Printer printer_, CompilerOptions mapOptions, bool shouldEmitSourceMaps)
    {
        // !!! sourceMapGenerator
        var options = host.Options();
        Generator sourceMapGenerator = null;
        if (shouldEmitSourceMaps)
        {
            sourceMapGenerator = SourceMapUtil.NewGenerator(
                jsFilePath.BaseName(),
                CompilerUtil.getSourceRoot(mapOptions),
                getSourceMapDirectory(mapOptions, jsFilePath, sourceFile),
                host.CaseSensitivity());
        }

        printer_.Write(sourceFile.AsNode(), sourceFile, writer, sourceMapGenerator);
        emitContext.Factory.ReleaseArenas();

        int sourceMapUrlPos = -1;
        RawSourceMap rawSourceMap = null;
        if (sourceMapGenerator != null)
        {
            if (mapOptions.SourceMap.IsTrue() || mapOptions.InlineSourceMap.IsTrue())
            {
                (emitResult.SourceMaps ??= []).Add(new SourceMapEmitResult
                {
                    InputSourceFileNames = sourceMapGenerator.Sources(),
                    SourceMap = rawSourceMap = sourceMapGenerator.RawSourceMap(),
                    GeneratedFile = jsFilePath.AsString(),
                });
            }

            string sourceMappingURL = getSourceMappingURL(
                mapOptions,
                sourceMapGenerator,
                jsFilePath,
                sourceMapFilePath,
                sourceFile);

            if (sourceMappingURL.Length > 0)
            {
                if (!writer.IsAtStartOfLine())
                {
                    writer.RawWrite(options.NewLine == NewLineKind.CRLF ? "\r\n" : "\n");
                }
                sourceMapUrlPos = writer.GetTextPos();
                writer.WriteComment("//# sourceMappingURL=");
                writer.WriteComment(sourceMappingURL);
            }

            // Write the source map
            if (!sourceMapFilePath.IsEmpty)
            {
                string sourceMap = rawSourceMap != null ? SourceMapJson.Marshal(rawSourceMap) : sourceMapGenerator.String(); // C#-only: not the same mappings twice
                var err = writeText(sourceMapFilePath, sourceMap, new WriteFileData { SourceFile = this.sourceFile });
                if (err != null)
                {
                    emitterDiagnostics.Add(AstUtil.NewCompilerDiagnostic(Diagnostics.Could_not_write_file_0_Colon_1, jsFilePath, err.Message));
                }
                else
                {
                    (emitResult.EmittedFiles ??= []).Add(sourceMapFilePath);
                }
            }
        }
        else
        {
            writer.WriteLine();
        }
        sourceMapGenerator?.Release();

        // Write the output file
        string text = writer.String();
        if (options.EmitBOM.IsTrue())
        {
            text = StringUtil.AddUTF8ByteOrderMark(text);
        }
        var data = new WriteFileData
        {
            SourceMapUrlPos = sourceMapUrlPos,
            Diagnostics = emitterDiagnostics.GetDiagnostics(),
            SourceFile = this.sourceFile,
        };
        var writeErr = writeText(jsFilePath, text, data);
        bool skippedDtsWrite = data.SkippedDtsWrite;
        if (writeErr != null)
        {
            emitterDiagnostics.Add(AstUtil.NewCompilerDiagnostic(Diagnostics.Could_not_write_file_0_Colon_1, jsFilePath, writeErr.Message));
        }
        else if (!skippedDtsWrite)
        {
            (emitResult.EmittedFiles ??= []).Add(jsFilePath);
        }

        // Reset state
        writer.Clear();
    }

    /// <summary>Go: <c>(*Emitter).writeText</c>.</summary>
    internal Exception writeText(RootedFilePath fileName, string text, WriteFileData data)
    {
        if (writeFile != null)
        {
            return writeFile(fileName, text, data);
        }
        return host.WriteFile(fileName, text);
    }

    /// <summary>Go: <c>(*Emitter).getMapRootDirectory</c>.</summary>
    internal RootedDirectoryPath getMapRootDirectory(SourceMapLocation mapRoot, SourceFile sourceFile)
    {
        var sourceMapDirectory = mapRoot.ResolveDirectory(
            host.CommonSourceDirectory(),
            host.BaseDirectory());
        if (sourceFile != null)
        {
            sourceMapDirectory = OutputPathsUtil.GetSourceFileNameInNewDir(
                sourceFile.FileName(),
                sourceMapDirectory,
                host.CommonSourceDirectory(),
                host.CaseSensitivity()).Directory();
        }
        return sourceMapDirectory;
    }

    /// <summary>Go: <c>(*Emitter).getSourceMapDirectory</c>.</summary>
    internal RootedDirectoryPath getSourceMapDirectory(CompilerOptions mapOptions, RootedFilePath filePath, SourceFile sourceFile)
    {
        if (!mapOptions.SourceRoot.IsEmpty)
        {
            return host.CommonSourceDirectory();
        }
        if (!mapOptions.MapRoot.IsEmpty)
        {
            return getMapRootDirectory(mapOptions.MapRoot, sourceFile);
        }
        return filePath.Directory();
    }

    /// <summary>Go: <c>(*Emitter).getSourceMappingURL</c>.</summary>
    internal string getSourceMappingURL(CompilerOptions mapOptions, Generator sourceMapGenerator, RootedFilePath filePath, RootedFilePath sourceMapFilePath, SourceFile sourceFile)
    {
        if (mapOptions.InlineSourceMap.IsTrue())
        {
            // Encode the sourceMap into the sourceMap url
            return sourceMapGenerator.Base64DataURL();
        }

        string sourceMapFile = sourceMapFilePath.BaseName();
        if (!mapOptions.MapRoot.IsEmpty)
        {
            var sourceMapDirectory = getMapRootDirectory(mapOptions.MapRoot, sourceFile);
            var sourceMapFilePath2 = sourceMapDirectory.ResolveFile(sourceMapFile);
            if (mapOptions.MapRoot.IsRelative())
            {
                return StringUtil.EncodeURI(
                    TsPathUtil.GetRelativePathToDirectoryOrUrl(
                        filePath.Directory().AsString(),
                        sourceMapFilePath2.AsString(),
                        true,
                        host.CaseSensitivity()));
            }
            return StringUtil.EncodeURI(sourceMapFilePath2.AsString());
        }
        return StringUtil.EncodeURI(sourceMapFile);
    }
}

/// <summary>Go: <c>compiler.declarationMapSource</c>.</summary>
internal sealed class declarationMapSource : Source
{
    internal RootedFilePath fileName;
    internal string text;
    internal int[] lineMap;

    public RootedFilePath FileName() => fileName;

    public string Text() => text;

    public int[] ECMALineMap() => lineMap;
}

/// <summary>Go: <c>compiler.SourceFileMayBeEmittedHost</c>.</summary>
public interface SourceFileMayBeEmittedHost
{
    CompilerOptions Options();
    SourceOutputAndProjectReference GetProjectReferenceFromSource(PathKey path);
    bool IsSourceFileFromExternalLibrary(SourceFile file);
    RootedDirectoryPath BaseDirectory();
    CaseSensitivity CaseSensitivity();
    SourceFile[] SourceFiles();
}

public static partial class CompilerUtil
{
    /// <summary>Go: <c>compiler.getModuleTransformer</c>.</summary>
    internal static Transformer getModuleTransformer(TransformOptions opts)
    {
        switch (opts.CompilerOptions.GetEmitModuleKind())
        {
            case ModuleKind.Preserve:
                // `ESModuleTransformer` contains logic for preserving CJS input syntax in `--module preserve`
                return ModuleTransformsUtil.NewESModuleTransformer(opts);

            case ModuleKind.ESNext:
            case ModuleKind.ES2022:
            case ModuleKind.ES2020:
            case ModuleKind.ES2015:
            case ModuleKind.Node20:
            case ModuleKind.Node18:
            case ModuleKind.Node16:
            case ModuleKind.NodeNext:
            case ModuleKind.CommonJS:
                return ModuleTransformsUtil.NewImpliedModuleTransformer(opts);

            default:
                return ModuleTransformsUtil.NewCommonJSModuleTransformer(opts);
        }
    }

    /// <summary>Go: <c>compiler.getScriptTransformers</c>.</summary>
    internal static List<Transformer> getScriptTransformers(EmitResolver emitResolver, TsSharp.Printing.EmitHost host, SourceFile sourceFile)
    {
        if (emitResolver == null || emitResolver.EmitContext() == null)
        {
            throw new InvalidOperationException("Script transformers require an EmitResolver with an EmitContext");
        }
        var emitContext = emitResolver.EmitContext();
        var tx = new List<Transformer>();
        var options = host.Options();

        // JS files don't use reference calculations as they don't do import elision, no need to calculate it
        bool importElisionEnabled = !options.VerbatimModuleSyntax.IsTrue() && !AstUtil.IsInJSFile(sourceFile.AsNode());
        bool jsxTransformEnabled = options.GetJSXTransformEnabled() && sourceFile.LanguageVariant == LanguageVariant.JSX;

        ReferenceResolver referenceResolver;
        if (importElisionEnabled || jsxTransformEnabled || !options.GetIsolatedModules() || options.EmitDecoratorMetadata.IsTrue())
        {
            referenceResolver = emitResolver;
        }
        else
        {
            referenceResolver = BinderUtil.NewReferenceResolver(options, new ReferenceResolverHooks());
        }

        var opts = new TransformOptions
        {
            Context = emitContext,
            CompilerOptions = options,
            Resolver = referenceResolver,
            EmitResolver = emitResolver,
            GetEmitModuleFormatOfFile = host.GetEmitModuleFormatOfFile,
            ContentMapperExtensionRewrites = host.ContentMapperExtensionRewrites(),
            ContentMapperExtensionForFileName = host.ContentMapperExtensionForFileName,
            CaseSensitivity = host.CaseSensitivity(),
        };

        // transform TypeScript syntax
        {
            // use type nodes to add metadata decorators
            if (options.EmitDecoratorMetadata.IsTrue())
            {
                tx.Add(TsTransformsUtil.NewMetadataTransformer(opts));
            }

            // erase types
            tx.Add(TsTransformsUtil.NewTypeEraserTransformer(opts));

            // elide imports
            if (importElisionEnabled)
            {
                tx.Add(TsTransformsUtil.NewImportElisionTransformer(opts));
            }

            // transform `enum`, `namespace`, and parameter properties
            tx.Add(TsTransformsUtil.NewRuntimeSyntaxTransformer(opts));

            if (options.ExperimentalDecorators.IsTrue())
            {
                tx.Add(TsTransformsUtil.NewLegacyDecoratorsTransformer(opts));
            }
        }

        if (jsxTransformEnabled)
        {
            tx.Add(JsxTransformsUtil.NewJSXTransformer(opts));
        }

        var downleveler = EsTransformsUtil.GetESTransformer(opts);
        if (downleveler != null)
        {
            tx.Add(downleveler);
        }

        tx.Add(EsTransformsUtil.NewUseStrictTransformer(opts));

        // transform module syntax
        tx.Add(getModuleTransformer(opts));

        // inlining (formerly done via substitutions)
        if (!options.GetIsolatedModules())
        {
            tx.Add(InlinersUtil.NewConstEnumInliningTransformer(opts));
        }
        return tx;
    }

    internal static declarationMapSource newDeclarationMapSource(SourceFile sourceFile)
    {
        string text = sourceFile.OriginalText();
        return new declarationMapSource
        {
            fileName = sourceFile.OriginalFileName(),
            text = text,
            lineMap = CoreUtil.ComputeECMALineStarts(text),
        };
    }

    internal static bool shouldEmitSourceMaps(CompilerOptions mapOptions, SourceFile sourceFile) =>
        (mapOptions.SourceMap.IsTrue() || mapOptions.InlineSourceMap.IsTrue()) &&
        !sourceFile.FileName().ExtensionIs(TsPathUtil.ExtensionJson);

    internal static string getSourceRoot(CompilerOptions mapOptions)
    {
        // Normalize source root and make sure it has trailing "/" so that it can be used to combine paths with the
        // relative paths of the sources list in the sourcemap
        string sourceRoot = mapOptions.SourceRoot.AsString();
        if (sourceRoot.Length > 0)
        {
            sourceRoot = TsPathUtil.EnsureTrailingDirectorySeparator(sourceRoot);
        }
        return sourceRoot;
    }

    /// <summary>Go: <c>compiler.sourceFileMayBeEmitted</c>.</summary>
    internal static bool sourceFileMayBeEmitted(SourceFile sourceFile, SourceFileMayBeEmittedHost host, bool forceDtsEmit, bool forceJsEmit)
    {
        // TODO: move this to outputpaths?
        var options = host.Options();
        // Js files are emitted only if option is enabled
        if (!forceJsEmit && options.NoEmitForJsFiles.IsTrue() && AstUtil.IsSourceFileJS(sourceFile))
        {
            return false;
        }

        // Declaration files are not emitted
        if (sourceFile.IsDeclarationFile)
        {
            return false;
        }

        // Runtime output for content-mapped files is owned by the external content mapper or build tool. Only
        // include them in the emit set when their transformed TypeScript can produce declarations.
        if (sourceFile.ContentMapper() != "" && !forceDtsEmit && !options.GetEmitDeclarations())
        {
            return false;
        }

        // Source file from node_modules are not emitted
        if (host.IsSourceFileFromExternalLibrary(sourceFile))
        {
            return false;
        }

        // forcing dts emit => file needs to be emitted
        if (forceDtsEmit || forceJsEmit)
        {
            return true;
        }

        // Check other conditions for file emit
        // Source files from referenced projects are not emitted
        var sourcePath = sourceFile.PathKey();
        var canonical = sourceFile.CanonicalSourceFile();
        if (canonical != null)
        {
            sourcePath = canonical.PathKey();
        }
        if (host.GetProjectReferenceFromSource(sourcePath) != null)
        {
            return false;
        }

        // Any non json file should be emitted
        if (!AstUtil.IsJsonSourceFile(sourceFile))
        {
            return true;
        }

        // Json file is not emitted if outDir is not specified
        if (options.OutDir.IsEmpty)
        {
            return false;
        }

        // Otherwise, if rootDir is specified or a config file exists, we know the common source directory and can check if the file would be emitted in the same location
        if (!options.RootDir.IsEmpty || !options.ConfigFilePath.IsEmpty)
        {
            var commonDir = OutputPathsUtil.GetCommonSourceDirectory(options, static () => null, host.BaseDirectory(), host.CaseSensitivity(), null);
            var outputPath = OutputPathsUtil.GetSourceFileNameInNewDir(
                sourceFile.FileName(),
                options.OutDir,
                commonDir,
                host.CaseSensitivity());
            if (host.CaseSensitivity().CompareFilePaths(sourceFile.FileName(), outputPath) == 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Go: <c>compiler.getSourceFilesToEmit</c>.</summary>
    internal static SourceFile[] getSourceFilesToEmit(SourceFileMayBeEmittedHost host, SourceFile[] targetSourceFiles, bool forceDtsEmit, bool forceJsEmit)
    {
        targetSourceFiles ??= host.SourceFiles();
        var result = new List<SourceFile>(targetSourceFiles.Length);
        foreach (var sourceFile in targetSourceFiles)
        {
            if (sourceFileMayBeEmitted(sourceFile, host, forceDtsEmit, forceJsEmit))
            {
                result.Add(sourceFile);
            }
        }
        return result.ToArray();
    }

    internal static bool isSourceFileNotJson(SourceFile file) => !AstUtil.IsJsonSourceFile(file);

    /// <summary>Go: <c>compiler.getDeclarationDiagnostics</c>.</summary>
    internal static Diagnostic[] getDeclarationDiagnostics(EmitHost host, SourceFile file)
    {
        // TODO: use p.getSourceFilesToEmit cache
        bool found = false;
        foreach (var f in getSourceFilesToEmit(host, [file], false, false))
        {
            if (isSourceFileNotJson(f) && f == file)
            {
                found = true;
                break;
            }
        }
        if (!found)
        {
            return [];
        }
        var options = host.Options();
        var emitResolver = host.NewEmitResolver(PrinterUtil.NewEmitContext());
        var transform = DeclarationsUtil.NewDeclarationTransformer(host, emitResolver, options, default);
        transform.TransformSourceFile(file);
        return transform.GetDiagnostics();
    }
}
