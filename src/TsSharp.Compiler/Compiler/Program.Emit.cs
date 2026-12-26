// Ported from TypeScript v7.1.2: tsc/internal/compiler/program.go (lines 1658-2803: global/declaration/semantic
// diagnostics, comment directives, counts, module formats, common source directory, Emit, ProgramLike,
// HandleNoEmitOptions, GetDiagnosticsOfAnyProgram, file lookups, ExplainFiles, package names, symlinks, plainJSErrors)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Localization;
using TsSharp.Module;
using TsSharp.ModuleSpecifiers;
using TsSharp.OutputPathing;
using TsSharp.PackageJsonParsing;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.SourceMap;
using TsSharp.Symlinks;
using TsSharp.TsOptions;
using TsSharp.TsPath;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.Compiling;

public sealed partial class Program
{
    public Diagnostic[] GetGlobalDiagnostics(Context ctx)
    {
        if (files.Length == 0 || ctx.Err() != null)
        {
            return null;
        }
        if (compilerCheckerPool != null)
        {
            bindSourceFiles(ctx);
            if (ctx.Err() != null)
            {
                return null;
            }
            return compilerCheckerPool.GetGlobalDiagnostics();
        }
        // For external pools (project system), global diagnostics are collected
        // incrementally as checkers are used, not via a bulk query.
        return null;
    }

    public Diagnostic[] GetDeclarationDiagnostics(Context ctx, SourceFile sourceFile) =>
        collectDiagnostics(ctx, sourceFile, true /*concurrent*/, getDeclarationDiagnosticsForFile);

    internal Diagnostic[] getSemanticDiagnosticsWithChecker(Context ctx, Checker c, SourceFile sourceFile)
    {
        var a = CompilerUtil.FilterNoEmitSemanticDiagnostics(getBindAndCheckDiagnosticsWithChecker(ctx, c, sourceFile, false /*includeDeferredGlobals*/), Options());
        var b = GetIncludeProcessorDiagnostics(sourceFile);
        return CompilerUtil.concat([a, b]);
    }

    /// <summary>
    /// getBindAndCheckDiagnosticsWithChecker gets semantic diagnostics for a single file using a caller-provided
    /// checker, including bind diagnostics, checker diagnostics, and handling of @ts-ignore/@ts-expect-error directives.
    /// </summary>
    internal Diagnostic[] getBindAndCheckDiagnosticsWithChecker(Context ctx, Checker fileChecker, SourceFile sourceFile, bool includeDeferredGlobals)
    {
        var compilerOptions = Options();
        if (SkipTypeChecking(sourceFile, false))
        {
            return null;
        }
        Diagnostic[] previousGlobals = null;
        if (includeDeferredGlobals)
        {
            previousGlobals = fileChecker.GetGlobalDiagnostics();
        }

        // Checker creation forces binding, so bind diagnostics will be populated.
        var diags = new List<Diagnostic>(sourceFile.BindDiagnostics() ?? []);
        diags.AddRange(fileChecker.GetDiagnostics(ctx.CancellationToken, sourceFile) ?? []);

        if (includeDeferredGlobals)
        {
            if (fileChecker.WasCanceled())
            {
                return null;
            }
            var currentGlobals = fileChecker.GetGlobalDiagnostics();
            if ((currentGlobals?.Length ?? 0) > (previousGlobals?.Length ?? 0))
            {
                foreach (var diagnostic in currentGlobals)
                {
                    if (!CompilerUtil.binarySearchFound(previousGlobals, diagnostic, AstUtil.CompareDiagnostics))
                    {
                        diags.Add(diagnostic);
                    }
                }
            }
        }

        bool isPlainJS = AstUtil.IsPlainJSFile(sourceFile, compilerOptions.CheckJs);
        if (isPlainJS)
        {
            var plain = new List<Diagnostic>();
            foreach (var d in diags)
            {
                if (CompilerUtil.plainJSErrors.Has(d.Code()))
                {
                    plain.Add(d);
                }
            }
            return plain.ToArray();
        }

        bool isJS = sourceFile.ScriptKind == ScriptKind.JS || sourceFile.ScriptKind == ScriptKind.JSX;
        bool isCheckJS = isJS && AstUtil.IsCheckJSEnabledForFile(sourceFile, compilerOptions);
        if (isCheckJS)
        {
            diags.AddRange(sourceFile.JSDocDiagnostics() ?? []);
        }

        var (filteredArray, directivesByLine) = getDiagnosticsWithPrecedingDirectives(sourceFile, diags.ToArray());
        var filtered = new List<Diagnostic>(filteredArray ?? []);
        if (directivesByLine != null)
        {
            // Go ranges over a map here; the result is sorted by the callers.
            foreach (var directive in directivesByLine.Values)
            {
                // Above we changed all used directive kinds to @ts-ignore, so any @ts-expect-error directives that
                // remain are unused and thus errors.
                if (directive.Kind == CommentDirectiveKind.ExpectError)
                {
                    filtered.Add(AstUtil.NewDiagnostic(sourceFile, directive.Loc, Diagnostics.Unused_ts_expect_error_directive));
                }
            }
        }
        return CompilerUtil.applyContentMapperDiagnosticDirectives(sourceFile, filtered.ToArray());
    }

    internal (Diagnostic[] filtered, Dictionary<int, CommentDirective> directivesByLine) getDiagnosticsWithPrecedingDirectives(SourceFile sourceFile, Diagnostic[] diags)
    {
        if (sourceFile.CommentDirectives is not { Count: > 0 })
        {
            return (diags, null);
        }
        // Build map of directives by line number
        var directivesByLine = new Dictionary<int, CommentDirective>();
        foreach (var directive in sourceFile.CommentDirectives)
        {
            int line = ScannerUtil.GetECMALineOfPosition(sourceFile, directive.Loc.Pos);
            directivesByLine[line] = directive;
        }
        var lineStarts = ScannerUtil.GetECMALineStarts(sourceFile);
        var filtered = new List<Diagnostic>(diags?.Length ?? 0);
        foreach (var diagnostic in diags ?? [])
        {
            bool ignoreDiagnostic = false;
            if (diagnostic.File() != sourceFile)
            {
                filtered.Add(diagnostic);
                continue;
            }
            for (int line = ScannerUtil.ComputeLineOfPosition(lineStarts, diagnostic.Pos()) - 1; line >= 0; line--)
            {
                // If line contains a @ts-ignore or @ts-expect-error directive, ignore this diagnostic and change
                // the directive kind to @ts-ignore to indicate it was used.
                if (directivesByLine.TryGetValue(line, out var directive))
                {
                    ignoreDiagnostic = true;
                    directive.Kind = CommentDirectiveKind.Ignore;
                    directivesByLine[line] = directive;
                    break;
                }
                // Stop searching backwards when we encounter a line that isn't blank or a comment.
                if (!CompilerUtil.isCommentOrBlankLine(sourceFile.Text(), lineStarts[line]))
                {
                    break;
                }
            }
            if (!ignoreDiagnostic)
            {
                filtered.Add(diagnostic);
            }
        }
        return (filtered.ToArray(), directivesByLine);
    }

    internal Diagnostic[] getDeclarationDiagnosticsForFile(Context ctx, SourceFile sourceFile)
    {
        if (sourceFile.IsDeclarationFile)
        {
            return [];
        }

        var (cached, ok) = declarationDiagnosticCache.Load(sourceFile);
        if (ok)
        {
            return cached;
        }

        var (host, done) = CompilerUtil.newEmitHost(ctx, this, sourceFile);
        try
        {
            var diagnostics = CompilerUtil.getDeclarationDiagnostics(host, sourceFile);
            (diagnostics, _) = declarationDiagnosticCache.LoadOrStore(sourceFile, diagnostics);
            return diagnostics;
        }
        finally
        {
            done();
        }
    }

    internal Diagnostic[] getSuggestionDiagnosticsWithChecker(Context ctx, Checker fileChecker, SourceFile sourceFile)
    {
        if (SkipTypeChecking(sourceFile, false))
        {
            return null;
        }

        return fileChecker.GetSuggestionDiagnostics(ctx.CancellationToken, sourceFile);
    }

    public int LineCount()
    {
        int count = 0;
        foreach (var file in files)
        {
            count += file.ECMALineMap().Length;
        }
        return count;
    }

    public int IdentifierCount()
    {
        int count = 0;
        foreach (var file in files)
        {
            count += file.IdentifierCount;
        }
        return count;
    }

    public int SymbolCount()
    {
        int count = 0;
        foreach (var file in files)
        {
            count += file.SymbolCount;
        }
        uint val = (uint)count;
        ForEachCheckerParallel((_, c) => Interlocked.Add(ref val, c.SymbolCount));
        return (int)Volatile.Read(ref val);
    }

    public int TypeCount()
    {
        uint val = 0;
        ForEachCheckerParallel((_, c) => Interlocked.Add(ref val, c.TypeCount));
        return (int)Volatile.Read(ref val);
    }

    public int InstantiationCount()
    {
        uint val = 0;
        ForEachCheckerParallel((_, c) => Interlocked.Add(ref val, c.TotalInstantiationCount));
        return (int)Volatile.Read(ref val);
    }

    Program ProgramLike.Program() => this;

    public SourceFileMetaData GetSourceFileMetaData(PathKey path) =>
        sourceFileMetaDatas.TryGetValue(path, out var meta) ? meta : default;

    /// <summary>C#-only: what the module format of a file depends on, for the methods below.</summary>
    private sealed class FormatInputs
    {
        internal SourceFile file;
        internal RootedFilePath fileName;
        internal CompilerOptions options;
        internal SourceFileMetaData metaData;
        internal ModuleKind emitModuleFormat;
    }

    // PERF: Go finds these with five lookups by path, each time, and the checker asks for almost every declared name. A slot holds the
    // file that asked last, since each checker works on one file at a time. Checkers that overwrite each other only do more work.
    private readonly FormatInputs[] formatInputs = new FormatInputs[64];

    private FormatInputs getFormatInputs(HasFileName file)
    {
        var sourceFile = file as SourceFile;
        ref var slot = ref formatInputs[RuntimeHelpers.GetHashCode(file) & 63];
        var inputs = Volatile.Read(ref slot);
        if (sourceFile == null || inputs == null || inputs.file != sourceFile)
        {
            inputs = new FormatInputs
            {
                file = sourceFile,
                fileName = CompilerUtil.getModuleFormatFileName(file),
                options = projectReferenceFileMapper.getCompilerOptionsForFile(file),
                metaData = GetSourceFileMetaData(file.PathKey()),
            };
            inputs.emitModuleFormat = AstUtil.GetEmitModuleFormatOfFileWorker(inputs.fileName, inputs.options, inputs.metaData);
            Volatile.Write(ref slot, inputs);
        }
        return inputs;
    }

    public ModuleKind GetEmitModuleFormatOfFile(HasFileName sourceFile) => getFormatInputs(sourceFile).emitModuleFormat;

    public ModuleKind GetEmitSyntaxForUsageLocation(HasFileName sourceFile, Node location)
    {
        var inputs = getFormatInputs(sourceFile);
        return CompilerUtil.getEmitSyntaxForUsageLocationWorker(inputs.fileName, inputs.metaData, location, inputs.options);
    }

    public ModuleKind GetImpliedNodeFormatForEmit(HasFileName sourceFile)
    {
        var inputs = getFormatInputs(sourceFile);
        return AstUtil.GetImpliedNodeFormatForEmitWorker(inputs.fileName, inputs.options.GetEmitModuleKind(), inputs.metaData);
    }

    public ModuleKind GetModeForUsageLocation(HasFileName sourceFile, Node location)
    {
        var inputs = getFormatInputs(sourceFile);
        return CompilerUtil.getModeForUsageLocation(inputs.fileName, inputs.metaData, location, inputs.options);
    }

    public ModuleKind GetModeForResolutionAtIndex(SourceFile sourceFile, int index)
    {
        var imports = sourceFile.Imports() ?? [];
        if (index < imports.Length)
        {
            return GetModeForUsageLocation(sourceFile, imports[index]);
        }
        index -= imports.Length;
        foreach (var augmentation in sourceFile.ModuleAugmentations ?? [])
        {
            if (augmentation.Kind == Kind.StringLiteral)
            {
                if (index == 0)
                {
                    return GetModeForUsageLocation(sourceFile, augmentation);
                }
                index--;
            }
        }
        throw new InvalidOperationException("resolution index out of range");
    }

    public ModuleKind GetDefaultResolutionModeForFile(HasFileName sourceFile)
    {
        var inputs = getFormatInputs(sourceFile);
        return CompilerUtil.getDefaultResolutionModeForFile(inputs.fileName, inputs.metaData, inputs.options);
    }

    public bool IsSourceFileDefaultLibrary(PathKey path) => libFiles.ContainsKey(path);

    public bool IsGlobalTypingsFile(RootedFilePath fileName)
    {
        if (!fileName.IsDeclarationFile())
        {
            return false;
        }
        return caseSensitivity.ContainsPath(GetGlobalTypingsCacheLocation(), fileName.AsPath());
    }

    public LibFile GetDefaultLibFile(PathKey path) => libFiles.TryGetValue(path, out var libFile) ? libFile : null;

    public RootedDirectoryPath CommonSourceDirectory()
    {
        lock (commonSourceDirectoryOnce)
        {
            if (!commonSourceDirectoryDone)
            {
                RootedFilePath[] emittedFiles()
                {
                    var result = new List<RootedFilePath>();
                    foreach (var file in files)
                    {
                        if (CompilerUtil.sourceFileMayBeEmitted(file, this, false /*forceDtsEmit*/, false /*forceJsEmit*/) && !file.IsDeclarationFile)
                        {
                            result.Add(file.FileName());
                        }
                    }
                    return result.ToArray();
                }
                commonSourceDirectory = OutputPathsUtil.GetCommonSourceDirectory(
                    Options(),
                    emittedFiles,
                    BaseDirectory(),
                    CaseSensitivity(),
                    checkSourceFilesBelongToPath);
                commonSourceDirectoryDone = true;
            }
            return commonSourceDirectory;
        }
    }

    internal bool checkSourceFilesBelongToPath(RootedFilePath[] sourceFiles, RootedDirectoryPath rootDirectory)
    {
        bool allFilesBelongToPath = true;
        foreach (var file in sourceFiles ?? [])
        {
            if (!caseSensitivity.ContainsFilePath(rootDirectory, file))
            {
                addProcessingDiagnostic(new processingDiagnostic
                {
                    kind = processingDiagnosticKind.ExplainingFileInclude,
                    explanation = new includeExplainingDiagnostic
                    {
                        file = caseSensitivity.PathKey(file.AsPath()),
                        message = Diagnostics.File_0_is_not_under_rootDir_1_rootDir_is_expected_to_contain_all_source_files,
                        args = [file.AsString(), rootDirectory.AsString()],
                    },
                });
                allFilesBelongToPath = false;
            }
        }

        return allFilesBelongToPath;
    }

    public EmitResult Emit(Context ctx, EmitOptions options)
    {
        if (ctx.Err() != null)
        {
            return null;
        }
        Action traceDone = hosts.Tracing?.Push(TsSharp.EventTracing.Phase.Emit, "emit", null, true);
        try
        {
            return emitWorker(ctx, options);
        }
        finally
        {
            traceDone?.Invoke();
        }
    }

    private EmitResult emitWorker(Context ctx, EmitOptions options)
    {
        if (!options.ForceEmit && options.EmitOnly != EmitOnly.BuilderSignature)
        {
            var result = CompilerUtil.HandleNoEmitOptions(
                ctx,
                this,
                options.TargetSourceFiles,
                null);
            if (result != null || ctx.Err() != null)
            {
                return result;
            }
        }

        string newLine = Options().NewLine.GetNewLineCharacter();
        // Go: a sync.Pool of writers; a thread-safe stack here.
        var writerPool = new System.Collections.Concurrent.ConcurrentBag<EmitTextWriter>();
        EmitTextWriter getWriter() => writerPool.TryTake(out var w) ? w : PrinterUtil.NewTextWriter(newLine, 0);
        var wg = CoreUtil.NewWorkGroup(CoreUtil.WorkGroupConcurrency(SingleThreaded()));
        var emitters = new List<Emitter>();
        bool forceDtsEmit = options.EmitOnly == EmitOnly.BuilderSignature || options.ForceEmit && options.EmitOnly == EmitOnly.Dts;
        bool forceJsEmit = options.ForceEmit && options.EmitOnly == EmitOnly.Js;
        var sourceFiles = getSourceFilesToEmit(options.TargetSourceFiles, forceDtsEmit, forceJsEmit);

        foreach (var sourceFile in sourceFiles)
        {
            if (ctx.Err() != null)
            {
                return null;
            }
            emitters.Add(new Emitter
            {
                writer = null,
                sourceFile = sourceFile,
                emitOnly = options.EmitOnly,
                forceEmit = options.ForceEmit,
                writeFile = (fileName, text, data) =>
                {
                    if (ctx.Err() is { } err)
                    {
                        return err;
                    }
                    if (options.WriteFile != null)
                    {
                        return options.WriteFile(fileName, text, data);
                    }
                    return Host().FS().WriteFile(fileName, text);
                },
                tr = hosts.Tracing,
            });
        }
        void transformFile(Emitter Emitter)
        {
            if (ctx.Err() != null)
            {
                return;
            }
            var sourceFile = Emitter.sourceFile;
            var (host, done) = CompilerUtil.newEmitHost(ctx, this, sourceFile);
            try
            {
                if (ctx.Err() != null)
                {
                    return;
                }
                Emitter.host = host;
                Emitter.paths = OutputPathsUtil.GetOutputPathsFor(sourceFile, host.Options(), host, new ForceEmitPaths
                {
                    Dts = forceDtsEmit,
                    Js = forceJsEmit,
                    DeclarationMap = options.ForceEmit && options.EmitOnly == EmitOnly.Dts,
                });
                Emitter.transform();
            }
            finally
            {
                done();
            }
        }
        void printFile(Emitter Emitter)
        {
            if (ctx.Err() != null)
            {
                return;
            }
            // take an unused writer
            var writer = getWriter();
            writer.Clear();

            // attach writer and print
            Emitter.writer = writer;
            Emitter.print();
            Emitter.writer = null;

            // put the writer back in the pool
            writerPool.Add(writer);
        }
        if (compilerCheckerPool != null && !SingleThreaded())
        {
            // Transform the files of each checker in one task. Transforming can create types and resolve symbols, so a
            // checker shared by concurrent tasks would do that work in an order that depends on scheduling. Files are
            // transformed in reverse program order, the order in which a single-threaded work group runs per-file tasks,
            // so that a program with one checker produces the same output whether or not it is single-threaded. Printing
            // does not use the checker, so it runs in tasks of its own. Single-threaded programs emit file by file instead,
            // since queued prints would only run after every file is transformed.
            foreach (var group in compilerCheckerPool.groupFilesByChecker(sourceFiles))
            {
                if (ctx.Err() != null)
                {
                    break;
                }
                if (group is not { Count: > 0 })
                {
                    continue;
                }
                wg.Queue(() =>
                {
                    for (int k = group.Count - 1; k >= 0; k--)
                    {
                        if (ctx.Err() != null)
                        {
                            return;
                        }
                        var Emitter = emitters[group[k]];
                        transformFile(Emitter);
                        if (ctx.Err() != null)
                        {
                            return;
                        }
                        wg.Queue(() => printFile(Emitter));
                    }
                });
            }
        }
        else
        {
            foreach (var Emitter in emitters)
            {
                if (ctx.Err() != null)
                {
                    break;
                }
                wg.Queue(() =>
                {
                    transformFile(Emitter);
                    printFile(Emitter);
                });
            }
        }

        // wait for emit to complete
        wg.RunAndWait();
        foreach (var writer in writerPool)
        {
            (writer as IGrowableWriter)?.Release(); // C#-only: an incremental program emits each file with a call of its own
        }
        if (ctx.Err() != null)
        {
            return null;
        }

        // collect results from emit, preserving input order
        var results = new EmitResult[emitters.Count];
        for (int i = 0; i < emitters.Count; i++)
        {
            results[i] = emitters[i].emitResult;
        }
        return CompilerUtil.CombineEmitResults(results);
    }

    public PathKey PathKeyForFileName(RootedFilePath fileName) => caseSensitivity.PathKey(fileName.AsPath());

    public SourceFile GetSourceFile(RootedFilePath fileName) => GetSourceFileByPath(PathKeyForFileName(fileName));

    public SourceFile GetSourceFileForResolvedModule(ResolvedModule resolved) =>
        getSourceFileWithRedirect(resolved.ResolvedFileName, resolved.ResolvedPath);

    internal SourceFile getSourceFileWithRedirect(RootedFilePath fileName, PathKey path)
    {
        var file = GetSourceFileByPath(path);
        if (file == null)
        {
            var filename = getParseFileRedirectByFileName(fileName);
            if (!filename.IsEmpty)
            {
                return GetSourceFile(filename);
            }
        }
        return file;
    }

    public Dictionary<PathKey, SourceFile> FilesByPath() => filesByPath;

    public SourceFile GetSourceFileByPath(PathKey path) => filesByPath.TryGetValue(path, out var file) ? file : null;

    public SourceFile GetSourceFileByNodeID(ulong id)
    {
        lock (sourceFilesByNodeIDOnce)
        {
            if (sourceFilesByNodeID == null)
            {
                var map = new Dictionary<ulong, SourceFile>(GetSourceFiles().Length);
                foreach (var file in GetSourceFiles())
                {
                    map[AstUtil.GetNodeId(file.AsNode())] = file;
                }
                sourceFilesByNodeID = map;
            }
        }
        return sourceFilesByNodeID.TryGetValue(id, out var result) ? result : null;
    }

    public bool HasSameFileNames(Program other)
    {
        static bool mapsEqual<TValue>(Dictionary<PathKey, TValue> a, Dictionary<PathKey, TValue> b, Func<TValue, TValue, bool> eq)
        {
            if ((a?.Count ?? 0) != (b?.Count ?? 0))
            {
                return false;
            }
            if (a == null || b == null)
            {
                return true;
            }
            foreach (var (k, v) in a)
            {
                if (!b.TryGetValue(k, out var bv) || !eq(v, bv))
                {
                    return false;
                }
            }
            return true;
        }
        // checks for casing differences on case-insensitive file systems
        return mapsEqual(filesByPath, other.filesByPath, static (a, b) => a.FileName() == b.FileName()) &&
            mapsEqual(redirectFilesByPath, other.redirectFilesByPath, static (a, b) => a.FileName() == b.FileName());
    }

    public SourceFile[] GetSourceFiles() => files;

    /// <summary>Testing only.</summary>
    public Dictionary<PathKey, List<FileIncludeReason>> GetIncludeReasons() => fileIncludeReasons;

    /// <summary>Testing only.</summary>
    public bool IsMissingPath(PathKey path) => missingFiles.Has(path);

    public void ExplainFiles(Context ctx, TextWriter w, Locale locale, RootedDirectoryPath currentDirectory)
    {
        if (ctx.Err() != null)
        {
            return;
        }
        string toRelativeFileName(RootedFilePath fileName)
        {
            var (relativePath, ok) = caseSensitivity.RelativePathFromDirectory(currentDirectory, fileName);
            if (ok)
            {
                return relativePath.AsString();
            }
            return fileName.AsString();
        }
        int filesExplained = 0;
        bool explainFile(HasFileName file)
        {
            if (ctx.Err() != null)
            {
                return false;
            }
            w.Write(toRelativeFileName(file.FileName()) + "\n");
            if (fileIncludeReasons.TryGetValue(file.PathKey(), out var reasons))
            {
                foreach (var reason in reasons)
                {
                    if (ctx.Err() != null)
                    {
                        return false;
                    }
                    // Go: fmt.Fprintln(w, "  ", text) separates operands with a space.
                    w.Write("   " + reason.toDiagnostic(this, true, currentDirectory).Localize(locale) + "\n");
                }
            }
            if (ctx.Err() != null)
            {
                return false;
            }
            foreach (var diag in includeProcessor.explainRedirectAndImpliedFormat(this, file.PathKey(), toRelativeFileName) ?? [])
            {
                if (ctx.Err() != null)
                {
                    return false;
                }
                w.Write("   " + diag.Localize(locale) + "\n");
            }
            filesExplained++;
            return true;
        }

        var redirectFiles = new List<redirectsFile>(redirectFilesByPath?.Count ?? 0);
        foreach (var file in redirectFilesByPath?.Values ?? (IEnumerable<redirectsFile>)[])
        {
            if (ctx.Err() != null)
            {
                return;
            }
            redirectFiles.Add(file);
        }
        GoSort.SortFunc(redirectFiles, static (a, b) => a.index - b.index);

        var allFiles = GetSourceFiles();
        int sourceFileIndex = 0;
        bool explainSourceFiles(int endIndex)
        {
            while (filesExplained < endIndex)
            {
                if (!explainFile(allFiles[sourceFileIndex]))
                {
                    return false;
                }
                sourceFileIndex++;
            }
            return true;
        }

        foreach (var redirectFile in redirectFiles)
        {
            // Explain all sourceFiles till we reach this redirectFile index
            if (!explainSourceFiles(redirectFile.index) || !explainFile(redirectFile))
            {
                return;
            }
        }

        // Explain any remaining sourceFiles
        explainSourceFiles(allFiles.Length + redirectFiles.Count);
    }

    public SourceFile GetLibFileFromReference(FileReference @ref)
    {
        var (name, ok) = TsOptionsUtil.GetLibFileName(@ref.FileName);
        if (!ok)
        {
            return null;
        }
        // Go ranges over a map; lib file names are unique, so the order does not matter.
        foreach (var (path, libFile) in libFiles)
        {
            if (libFile.Name == name)
            {
                return GetSourceFileByPath(path);
            }
        }
        return null;
    }

    public ResolvedTypeReferenceDirective GetResolvedTypeReferenceDirectiveFromTypeReferenceDirective(FileReference typeRef, SourceFile sourceFile) =>
        GetResolvedTypeReferenceDirective(sourceFile, typeRef.FileName, getModeForTypeReferenceDirectiveInFile(typeRef, sourceFile));

    public ResolvedTypeReferenceDirective GetResolvedTypeReferenceDirective(HasFileName file, string typeDirectiveName, ModuleKind mode)
    {
        if (typeResolutionsInFile.TryGetValue(file.PathKey(), out var resolutions) && resolutions != null)
        {
            if (resolutions.TryGetValue(new ModeAwareCacheKey(typeDirectiveName, mode), out var resolved))
            {
                return resolved;
            }
        }
        return null;
    }

    public Dictionary<PathKey, Dictionary<ModeAwareCacheKey, ResolvedTypeReferenceDirective>> GetResolvedTypeReferenceDirectives() => typeResolutionsInFile;

    internal ModuleKind getModeForTypeReferenceDirectiveInFile(FileReference @ref, SourceFile sourceFile)
    {
        if (@ref.ResolutionMode != ResolutionMode.None)
        {
            return @ref.ResolutionMode;
        }
        return GetDefaultResolutionModeForFile(sourceFile);
    }

    public bool IsSourceFileFromExternalLibrary(SourceFile file) => sourceFilesFoundSearchingNodeModules.Has(file.PathKey());

    public (string moduleReference, Node specifier) GetJSXRuntimeImportSpecifier(PathKey path)
    {
        if (jsxRuntimeImportSpecifiers != null && jsxRuntimeImportSpecifiers.TryGetValue(path, out var result) && result != null)
        {
            return (result.moduleReference, result.specifier);
        }
        return ("", null);
    }

    public Node GetImportHelpersImportSpecifier(PathKey path) =>
        importHelpersImportSpecifiers != null && importHelpersImportSpecifiers.TryGetValue(path, out var specifier) ? specifier : null;

    public bool SourceFileMayBeEmitted(SourceFile sourceFile, bool forceDtsEmit) =>
        CompilerUtil.sourceFileMayBeEmitted(sourceFile, this, forceDtsEmit, false);

    public Set<string> ResolvedPackageNames() => collectPackageNames().resolved;

    public Set<string> UnresolvedPackageNames() => collectPackageNames().unresolved;

    public Set<string> DeepImportPackageNames() => collectPackageNames().deepImportPackages;

    internal packageNamesInfo collectPackageNames() => packageNames.getValue(() =>
    {
        var resolver = newResolver();
        var info = new packageNamesInfo { resolved = new Set<string>(), unresolved = new Set<string>(), deepImportPackages = new Set<string>() };
        foreach (var file in files)
        {
            if (IsSourceFileDefaultLibrary(file.PathKey()) || IsSourceFileFromExternalLibrary(file) || file.FileName().ContainsLowercaseDirectorySequence("/node_modules/"))
            {
                // Checking for /node_modules/ is a little imprecise, but ATA treats locally installed typings
                // as root files, which would not pass IsSourceFileFromExternalLibrary.
                continue;
            }
            foreach (var imp in file.Imports() ?? [])
            {
                if (AstUtil.IsSourcePhaseImport(imp.Parent) || TsPathUtil.IsExternalModuleNameRelative(imp.Text()))
                {
                    continue;
                }
                if (resolvedModules.TryGetValue(file.PathKey(), out var resolvedModulesInFile) && resolvedModulesInFile != null)
                {
                    var key = new ModeAwareCacheKey(imp.Text(), GetModeForUsageLocation(file, imp));
                    if (resolvedModulesInFile.TryGetValue(key, out var resolvedModule) && resolvedModule.IsResolved())
                    {
                        if (!resolvedModule.IsExternalLibraryImport)
                        {
                            continue;
                        }
                        // Priority order for getting package name:
                        // 1. PackageId.Name (requires both name and version in package.json)
                        string name = resolvedModule.PackageId.Name ?? "";
                        if (name == "")
                        {
                            // 2. GetPackageScopeForPath - get name from package.json in the package directory
                            var packageScope = resolver.GetPackageScopeForPath(resolvedModule.ResolvedFileName.Directory());
                            if (packageScope != null && packageScope.Exists())
                            {
                                var (scopeName, ok) = packageScope.Contents.Name.GetValue();
                                if (ok)
                                {
                                    name = scopeName;
                                }
                            }
                        }
                        if (name == "")
                        {
                            // 3. GetPackageNameFromDirectory - extract from node_modules path
                            name = ModuleSpecifiersUtil.GetPackageNameFromDirectory(resolvedModule.ResolvedFileName.AsPath());
                        }
                        // 4. If all fail, don't add empty string
                        if (name != "")
                        {
                            info.resolved.Add(name);
                            // Detect deep imports: subpath imports in packages without exports.
                            // These are imports like "lodash/fp" where the package has no exports
                            // map, so auto-import can only find them via recursive directory search.
                            var (_, rest) = ModuleUtil.ParsePackageName(imp.Text());
                            if (rest != "")
                            {
                                var scope = resolver.GetPackageScopeForPath(resolvedModule.ResolvedFileName.Directory());
                                if (scope != null && scope.Exists() && !scope.Contents.Exports.IsPresent())
                                {
                                    info.deepImportPackages.Add(ModuleUtil.GetPackageNameFromTypesPackageName(name));
                                }
                            }
                        }
                        continue;
                    }
                }
                info.unresolved.Add(imp.Text());
            }
        }
        return info;
    });

    public bool IsLibFile(SourceFile sourceFile) => libFiles.ContainsKey(sourceFile.PathKey());

    public bool HasTSFile()
    {
        lock (hasTSFileOnce)
        {
            if (!hasTSFileDone)
            {
                foreach (var file in files)
                {
                    if (file.FileName().HasImplementationTSFileExtension())
                    {
                        hasTSFile = true;
                        break;
                    }
                }
                hasTSFileDone = true;
            }
            return hasTSFile;
        }
    }

    public KnownSymlinks GetSymlinkCache() => knownSymlinks.getValue(() =>
    {
        var resolver = newResolver();
        var known = SymlinksUtil.NewKnownSymlinks(CaseSensitivity());

        // Resolved modules store realpath information when they're resolved inside node_modules
        if (resolvedModules.Count > 0 || typeResolutionsInFile.Count > 0)
        {
            known.SetSymlinksFromResolutions(ForEachResolvedModule, ForEachResolvedTypeReferenceDirective);
        }

        // Check other dependencies for symlinks
        var seenPackageJsons = new Set<PathKey>();
        // Go ranges over a map here; each package.json is processed once whatever the order.
        foreach (var (filePath, meta) in sourceFileMetaDatas)
        {
            if (meta.PackageJsonDirectory.IsEmpty ||
                !SourceFileMayBeEmitted(GetSourceFileByPath(filePath), false) ||
                !seenPackageJsons.AddIfAbsent(caseSensitivity.PathKey(meta.PackageJsonDirectory.AsPath())))
            {
                continue;
            }
            var packageJsonName = meta.PackageJsonDirectory.ResolveFile("package.json");
            var info = GetPackageJsonInfo(packageJsonName);
            if (info.GetContents() == null)
            {
                continue;
            }

            foreach (var dep in info.GetContents().GetRuntimeDependencyNames().Keys() ?? [])
            {
                // Skip work in common case: we already saved a symlink for this package directory
                // in the node_modules adjacent to this package.json
                var possibleDirectoryPath = caseSensitivity.PathKey(meta.PackageJsonDirectory.ResolveDirectory(TsPathUtil.CombinePaths("node_modules", dep)).AsPath());
                if (known.HasDirectory(possibleDirectoryPath))
                {
                    continue;
                }
                if (!dep.StartsWith("@types", StringComparison.Ordinal))
                {
                    var possibleTypesDirectoryPath = caseSensitivity.PathKey(meta.PackageJsonDirectory.ResolveDirectory(TsPathUtil.CombinePaths("node_modules", ModuleUtil.GetTypesPackageName(dep))).AsPath());
                    if (known.HasDirectory(possibleTypesDirectoryPath))
                    {
                        continue;
                    }
                }

                var packageResolution = resolver.ResolvePackageDirectory(dep, packageJsonName, ResolutionMode.CommonJS, null);
                if (packageResolution.IsResolved() && !packageResolution.OriginalPath.IsEmpty)
                {
                    known.ProcessResolution(
                        TsPathUtil.RootedDirectoryPathFromPath(packageResolution.OriginalPath.AsPath()).ResolveFile("package.json"),
                        TsPathUtil.RootedDirectoryPathFromPath(packageResolution.ResolvedFileName.AsPath()).ResolveFile("package.json"));
                }
            }
        }
        return known;
    });

    public void ForEachResolvedModule(ResolvedModuleCallback callback, SourceFile file) =>
        CompilerUtil.forEachResolution(resolvedModules, (resolution, name, mode, path) => callback(resolution, name, mode, path), file);

    public void ForEachResolvedTypeReferenceDirective(ResolvedTypeReferenceDirectiveCallback callback, SourceFile file) =>
        CompilerUtil.forEachResolution(typeResolutionsInFile, (resolution, name, mode, path) => callback(resolution, name, mode, path), file);
}

/// <summary>Go: <c>compiler.WriteFileData</c>.</summary>
public sealed class WriteFileData
{
    public int SourceMapUrlPos;
    public object BuildInfo;
    public Diagnostic[] Diagnostics;
    public bool SkippedDtsWrite;
    public SourceFile SourceFile;
}

/// <summary>Go: <c>compiler.WriteFile</c>.</summary>
public delegate Exception WriteFile(RootedFilePath fileName, string text, WriteFileData data);

/// <summary>Go: <c>compiler.EmitOptions</c>.</summary>
public struct EmitOptions
{
    /// <summary>Source files to emit. If null, emits all files.</summary>
    public SourceFile[] TargetSourceFiles;
    public EmitOnly EmitOnly;
    public bool ForceEmit;
    public WriteFile WriteFile;
}

/// <summary>Go: <c>compiler.EmitResult</c>.</summary>
public sealed class EmitResult
{
    public bool EmitSkipped;
    /// <summary>Contains declaration emit diagnostics.</summary>
    public List<Diagnostic> Diagnostics;
    /// <summary>Array of files the compiler wrote to disk.</summary>
    public List<RootedFilePath> EmittedFiles;
    /// <summary>Array of sourceMapData if compiler emitted sourcemaps.</summary>
    public List<SourceMapEmitResult> SourceMaps;
}

/// <summary>Go: <c>compiler.SourceMapEmitResult</c>.</summary>
public sealed class SourceMapEmitResult
{
    /// <summary>Input source file (which one can use on program to get the file), 1:1 mapping with the sourceMap.sources list.</summary>
    public string[] InputSourceFileNames;
    public RawSourceMap SourceMap;
    public string GeneratedFile;
}

/// <summary>Go: <c>compiler.ProgramLike</c>.</summary>
public interface ProgramLike
{
    CompilerOptions Options();
    SourceFile GetSourceFile(RootedFilePath fileName);
    SourceFile[] GetSourceFiles();
    Diagnostic[] GetConfigFileParsingDiagnostics();
    Diagnostic[] GetSyntacticDiagnostics(Context ctx, SourceFile file);
    Diagnostic[] GetBindDiagnostics(Context ctx, SourceFile file);
    Diagnostic[] GetProgramDiagnostics();
    Diagnostic[] GetGlobalDiagnostics(Context ctx);
    Diagnostic[] GetSemanticDiagnostics(Context ctx, SourceFile file);
    Diagnostic[] GetDeclarationDiagnostics(Context ctx, SourceFile file);
    Diagnostic[] GetSuggestionDiagnostics(Context ctx, SourceFile file);
    EmitResult Emit(Context ctx, EmitOptions options);
    RootedDirectoryPath CommonSourceDirectory();
    bool IsSourceFileDefaultLibrary(PathKey path);
    Program Program();
}

public static partial class CompilerUtil
{
    public static Diagnostic[] FilterNoEmitSemanticDiagnostics(Diagnostic[] diagnostics, CompilerOptions options)
    {
        if (!options.NoEmit.IsTrue())
        {
            return diagnostics;
        }
        return CoreUtil.Filter(diagnostics, static d => !d.SkippedOnNoEmit());
    }

    internal static Diagnostic[] applyContentMapperDiagnosticDirectives(SourceFile sourceFile, Diagnostic[] diags)
    {
        var directives = sourceFile.DiagnosticDirectives();
        if (directives is not { Length: > 0 })
        {
            return diags;
        }
        var used = new bool[directives.Length];
        bool markUsed(Diagnostic diag)
        {
            if (diag.File() != sourceFile || diag.Source() != "")
            {
                return false;
            }
            for (int i = 0; i < directives.Length; i++)
            {
                var directive = directives[i];
                if (diag.Pos() >= directive.VirtualRange.Pos && diag.Pos() < directive.VirtualRange.End)
                {
                    used[i] = true;
                    return true;
                }
            }
            return false;
        }
        var filtered = new List<Diagnostic>(diags?.Length ?? 0);
        foreach (var diag in diags ?? [])
        {
            if (!markUsed(diag))
            {
                filtered.Add(diag);
            }
        }
        for (int i = 0; i < directives.Length; i++)
        {
            var directive = directives[i];
            if (directive.Policy == MappedDiagnosticDirectivePolicy.Expect && !used[i])
            {
                filtered.Add(AstUtil.NewExternalDiagnostic(
                    sourceFile,
                    directive.OriginalRange,
                    directive.Source,
                    Category.Error,
                    directive.UnusedCode,
                    directive.UnusedMessageText));
            }
        }
        return filtered.ToArray();
    }

    internal static bool isCommentOrBlankLine(string text, int pos)
    {
        while (pos < text.Length && (text[pos] == ' ' || text[pos] == '\t'))
        {
            pos++;
        }
        return pos == text.Length ||
            pos < text.Length && (text[pos] == '\r' || text[pos] == '\n') ||
            pos + 1 < text.Length && text[pos] == '/' && text[pos + 1] == '/';
    }

    public static Diagnostic[] SortAndDeduplicateDiagnostics(Diagnostic[] diagnostics)
    {
        diagnostics = diagnostics == null ? [] : (Diagnostic[])diagnostics.Clone();
        GoSort.SortFunc<Diagnostic>(diagnostics, AstUtil.CompareDiagnostics);
        return compactAndMergeRelatedInfos(diagnostics);
    }

    /// <summary>
    /// Remove duplicate diagnostics and, for sequences of diagnostics that differ only by related information, create a
    /// single diagnostic with sorted and deduplicated related information.
    /// </summary>
    internal static Diagnostic[] compactAndMergeRelatedInfos(Diagnostic[] diagnostics)
    {
        if (diagnostics.Length < 2)
        {
            return diagnostics;
        }
        int i = 0;
        int j = 0;
        while (i < diagnostics.Length)
        {
            var d = diagnostics[i];
            int n = 1;
            while (i + n < diagnostics.Length && AstUtil.EqualDiagnosticsNoRelatedInfo(d, diagnostics[i + n]))
            {
                n++;
            }
            if (n > 1)
            {
                List<Diagnostic> relatedInfos = null;
                for (int k = 0; k < n; k++)
                {
                    var infos = diagnostics[i + k].RelatedInformation();
                    if (infos != null)
                    {
                        (relatedInfos ??= []).AddRange(infos);
                    }
                }
                if (relatedInfos != null)
                {
                    GoSort.SortFunc(relatedInfos, AstUtil.CompareDiagnostics);
                    relatedInfos = compactFunc(relatedInfos, AstUtil.EqualDiagnostics);
                    d = d.Clone().SetRelatedInfo(relatedInfos);
                }
            }
            diagnostics[j] = d;
            i += n;
            j++;
        }
        return diagnostics.AsSpan(0, j).ToArray();
    }

    /// <summary>Go: <c>slices.CompactFunc</c>.</summary>
    internal static List<T> compactFunc<T>(List<T> s, Func<T, T, bool> eq)
    {
        if (s.Count < 2)
        {
            return s;
        }
        var result = new List<T>(s.Count) { s[0] };
        for (int k = 1; k < s.Count; k++)
        {
            if (!eq(result[^1], s[k]))
            {
                result.Add(s[k]);
            }
        }
        return result;
    }

    /// <summary>Go: <c>_, found := slices.BinarySearchFunc(x, target, cmp)</c>.</summary>
    internal static bool binarySearchFound<T>(T[] x, T target, Func<T, T, int> cmp)
    {
        if (x == null)
        {
            return false;
        }
        int lo = 0, hi = x.Length;
        while (lo < hi)
        {
            int mid = (int)((uint)(lo + hi) >> 1);
            if (cmp(x[mid], target) < 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }
        return lo < x.Length && cmp(x[lo], target) == 0;
    }

    public static EmitResult CombineEmitResults(EmitResult[] results)
    {
        var result = new EmitResult();
        foreach (var emitResult in results)
        {
            if (emitResult == null)
            {
                continue; // Skip null results
            }
            if (emitResult.EmitSkipped)
            {
                result.EmitSkipped = true;
            }
            if (emitResult.Diagnostics != null)
            {
                (result.Diagnostics ??= []).AddRange(emitResult.Diagnostics);
            }
            if (emitResult.EmittedFiles != null)
            {
                (result.EmittedFiles ??= []).AddRange(emitResult.EmittedFiles);
            }
            if (emitResult.SourceMaps != null)
            {
                (result.SourceMaps ??= []).AddRange(emitResult.SourceMaps);
            }
        }
        return result;
    }

    /// <summary>Go: <c>compiler.HandleNoEmitOptions</c> — mirrors tsc's handleNoEmitOptions.</summary>
    public static EmitResult HandleNoEmitOptions(Context ctx, ProgramLike program, SourceFile[] files, Func<EmitResult> emitBuildInfo)
    {
        if (!program.Options().NoEmit.IsTrue())
        {
            if (!program.Options().NoEmitOnError.IsTrue())
            {
                return null; // NoEmit is false and NoEmitOnError is also false, so we can proceed with normal emit
            }

            var diagnostics = GetDiagnosticsOfAnyProgram(
                ctx,
                program,
                files,
                true,
                program.GetBindDiagnostics,
                program.GetSemanticDiagnostics);
            if (diagnostics.Count == 0)
            {
                return null; // NoEmitOnError is enabled, but no diagnostics were found, so we can proceed with emitting
            }
            return new EmitResult
            {
                Diagnostics = diagnostics,
                EmitSkipped = true,
            };
        }
        if (files != null)
        {
            return new EmitResult { EmitSkipped = true };
        }
        if (emitBuildInfo != null)
        {
            var result = emitBuildInfo();
            if (result != null)
            {
                return result;
            }
        }
        return new EmitResult();
    }

    public static List<Diagnostic> GetDiagnosticsOfAnyProgram(
        Context ctx,
        ProgramLike program,
        SourceFile[] files,
        bool skipNoEmitCheckForDtsDiagnostics,
        Func<Context, SourceFile, Diagnostic[]> getBindDiagnostics,
        Func<Context, SourceFile, Diagnostic[]> getSemanticDiagnostics)
    {
        if (ctx.Err() != null)
        {
            return null;
        }
        var allDiagnostics = new List<Diagnostic>(program.GetConfigFileParsingDiagnostics() ?? []);
        int configFileParsingDiagnosticsLength = allDiagnostics.Count;

        List<Diagnostic> appendDiagnosticsForAllFiles(List<Diagnostic> diagnostics, Func<Context, SourceFile, Diagnostic[]> getDiagnostics)
        {
            diagnostics ??= [];
            if (ctx.Err() != null)
            {
                return diagnostics;
            }
            if (files == null)
            {
                diagnostics.AddRange(getDiagnostics(ctx, null) ?? []);
                return diagnostics;
            }
            foreach (var file in files)
            {
                if (ctx.Err() != null)
                {
                    break;
                }
                diagnostics.AddRange(getDiagnostics(ctx, file) ?? []);
            }
            return diagnostics;
        }

        var syntacticDiagnostics = appendDiagnosticsForAllFiles(null, program.GetSyntacticDiagnostics);
        if (syntacticDiagnostics.Count > 0)
        {
            // Per-file content mapper failures are syntactic diagnostics, but the locationless diagnostic
            // that disables a repeatedly failing mapper must still be reported.
            allDiagnostics.AddRange(program.Program().contentMapperDiagnostics ?? []);
        }
        allDiagnostics.AddRange(syntacticDiagnostics);

        // If we didn't have any syntactic errors, then also try getting the program (options),
        // global and semantic errors.
        if (allDiagnostics.Count == configFileParsingDiagnosticsLength)
        {
            allDiagnostics.AddRange(program.GetProgramDiagnostics() ?? []);

            // Do binding early so we can track the time.
            appendDiagnosticsForAllFiles(null, getBindDiagnostics);

            if (program.Options().ListFilesOnly.IsFalseOrUnknown())
            {
                allDiagnostics.AddRange(program.GetGlobalDiagnostics(ctx) ?? []);

                if (allDiagnostics.Count == configFileParsingDiagnosticsLength)
                {
                    allDiagnostics = appendDiagnosticsForAllFiles(allDiagnostics, getSemanticDiagnostics);
                    if (program is Program p)
                    {
                        // Incremental programs cache checking globals with file diagnostics;
                        // a late sweep would also collect incidental signature-generation globals.
                        allDiagnostics.AddRange(p.GetGlobalDiagnostics(ctx) ?? []);
                    }
                }

                if ((skipNoEmitCheckForDtsDiagnostics || program.Options().NoEmit.IsTrue()) && program.Options().GetEmitDeclarations() && allDiagnostics.Count == configFileParsingDiagnosticsLength)
                {
                    allDiagnostics = appendDiagnosticsForAllFiles(allDiagnostics, program.GetDeclarationDiagnostics);
                }
            }
        }
        return allDiagnostics;
    }

    internal static void forEachResolution<T>(Dictionary<PathKey, Dictionary<ModeAwareCacheKey, T>> resolutionCache, Action<T, string, ModuleKind, PathKey> callback, SourceFile file)
    {
        if (file != null)
        {
            if (resolutionCache.TryGetValue(file.PathKey(), out var resolutions) && resolutions != null)
            {
                foreach (var (key, resolution) in resolutions)
                {
                    callback(resolution, key.Name, key.Mode, file.PathKey());
                }
            }
        }
        else
        {
            foreach (var (filePath, resolutions) in resolutionCache)
            {
                if (resolutions == null) continue;
                foreach (var (key, resolution) in resolutions)
                {
                    callback(resolution, key.Name, key.Mode, filePath);
                }
            }
        }
    }

    internal static readonly Set<int> plainJSErrors = CollectionsUtil.NewSetFromItems(
        // binder errors
        Diagnostics.Cannot_redeclare_block_scoped_variable_0.Code(),
        Diagnostics.A_module_cannot_have_multiple_default_exports.Code(),
        Diagnostics.Another_export_default_is_here.Code(),
        Diagnostics.The_first_export_default_is_here.Code(),
        Diagnostics.Identifier_expected_0_is_a_reserved_word_at_the_top_level_of_a_module.Code(),
        Diagnostics.Identifier_expected_0_is_a_reserved_word_in_strict_mode_Modules_are_automatically_in_strict_mode.Code(),
        Diagnostics.Identifier_expected_0_is_a_reserved_word_that_cannot_be_used_here.Code(),
        Diagnostics.X_constructor_is_a_reserved_word.Code(),
        Diagnostics.X_delete_cannot_be_called_on_an_identifier_in_strict_mode.Code(),
        Diagnostics.Code_contained_in_a_class_is_evaluated_in_JavaScript_s_strict_mode_which_does_not_allow_this_use_of_0_For_more_information_see_https_Colon_Slash_Slashdeveloper_mozilla_org_Slashen_US_Slashdocs_SlashWeb_SlashJavaScript_SlashReference_SlashStrict_mode.Code(),
        Diagnostics.Invalid_use_of_0_Modules_are_automatically_in_strict_mode.Code(),
        Diagnostics.Invalid_use_of_0_in_strict_mode.Code(),
        Diagnostics.A_label_is_not_allowed_here.Code(),
        Diagnostics.X_with_statements_are_not_allowed_in_strict_mode.Code(),
        // grammar errors
        Diagnostics.A_break_statement_can_only_be_used_within_an_enclosing_iteration_or_switch_statement.Code(),
        Diagnostics.A_break_statement_can_only_jump_to_a_label_of_an_enclosing_statement.Code(),
        Diagnostics.A_class_declaration_without_the_default_modifier_must_have_a_name.Code(),
        Diagnostics.A_class_member_cannot_have_the_0_keyword.Code(),
        Diagnostics.A_comma_expression_is_not_allowed_in_a_computed_property_name.Code(),
        Diagnostics.A_continue_statement_can_only_be_used_within_an_enclosing_iteration_statement.Code(),
        Diagnostics.A_continue_statement_can_only_jump_to_a_label_of_an_enclosing_iteration_statement.Code(),
        Diagnostics.A_default_clause_cannot_appear_more_than_once_in_a_switch_statement.Code(),
        Diagnostics.A_default_export_must_be_at_the_top_level_of_a_file_or_module_declaration.Code(),
        Diagnostics.A_deferred_import_must_specify_a_namespace_binding.Code(),
        Diagnostics.A_definite_assignment_assertion_is_not_permitted_in_this_context.Code(),
        Diagnostics.A_destructuring_declaration_must_have_an_initializer.Code(),
        Diagnostics.A_get_accessor_cannot_have_parameters.Code(),
        Diagnostics.A_rest_element_cannot_contain_a_binding_pattern.Code(),
        Diagnostics.A_rest_element_cannot_have_a_property_name.Code(),
        Diagnostics.A_rest_element_cannot_have_an_initializer.Code(),
        Diagnostics.A_rest_element_must_be_last_in_a_destructuring_pattern.Code(),
        Diagnostics.A_rest_parameter_cannot_have_an_initializer.Code(),
        Diagnostics.A_rest_parameter_must_be_last_in_a_parameter_list.Code(),
        Diagnostics.A_rest_parameter_or_binding_pattern_may_not_have_a_trailing_comma.Code(),
        Diagnostics.A_return_statement_cannot_be_used_inside_a_class_static_block.Code(),
        Diagnostics.A_set_accessor_cannot_have_rest_parameter.Code(),
        Diagnostics.A_set_accessor_must_have_exactly_one_parameter.Code(),
        Diagnostics.A_source_phase_import_must_specify_a_local_binding.Code(),
        Diagnostics.An_export_declaration_can_only_be_used_at_the_top_level_of_a_module.Code(),
        Diagnostics.An_export_declaration_cannot_have_modifiers.Code(),
        Diagnostics.An_import_declaration_can_only_be_used_at_the_top_level_of_a_module.Code(),
        Diagnostics.An_import_declaration_cannot_have_modifiers.Code(),
        Diagnostics.An_object_member_cannot_be_declared_optional.Code(),
        Diagnostics.Argument_of_dynamic_import_cannot_be_spread_element.Code(),
        Diagnostics.Cannot_assign_to_private_method_0_Private_methods_are_not_writable.Code(),
        Diagnostics.Cannot_redeclare_identifier_0_in_catch_clause.Code(),
        Diagnostics.Catch_clause_variable_cannot_have_an_initializer.Code(),
        Diagnostics.Class_decorators_can_t_be_used_with_static_private_identifier_Consider_removing_the_experimental_decorator.Code(),
        Diagnostics.Classes_can_only_extend_a_single_class.Code(),
        Diagnostics.Classes_may_not_have_a_field_named_constructor.Code(),
        Diagnostics.Did_you_mean_to_use_a_Colon_An_can_only_follow_a_property_name_when_the_containing_object_literal_is_part_of_a_destructuring_pattern.Code(),
        Diagnostics.Duplicate_label_0.Code(),
        Diagnostics.Dynamic_imports_can_only_accept_a_module_specifier_and_an_optional_set_of_attributes_as_arguments.Code(),
        Diagnostics.X_for_await_loops_cannot_be_used_inside_a_class_static_block.Code(),
        Diagnostics.JSX_attributes_must_only_be_assigned_a_non_empty_expression.Code(),
        Diagnostics.JSX_elements_cannot_have_multiple_attributes_with_the_same_name.Code(),
        Diagnostics.JSX_expressions_may_not_use_the_comma_operator_Did_you_mean_to_write_an_array.Code(),
        Diagnostics.JSX_property_access_expressions_cannot_include_JSX_namespace_names.Code(),
        Diagnostics.Jump_target_cannot_cross_function_boundary.Code(),
        Diagnostics.Line_terminator_not_permitted_before_arrow.Code(),
        Diagnostics.Modifiers_cannot_appear_here.Code(),
        Diagnostics.Named_and_namespace_imports_are_not_allowed_in_a_source_phase_import.Code(),
        Diagnostics.Only_a_single_variable_declaration_is_allowed_in_a_for_in_statement.Code(),
        Diagnostics.Only_a_single_variable_declaration_is_allowed_in_a_for_of_statement.Code(),
        Diagnostics.Optional_chaining_cannot_be_used_with_import_source.Code(),
        Diagnostics.Private_identifiers_are_not_allowed_outside_class_bodies.Code(),
        Diagnostics.Private_identifiers_are_only_allowed_in_class_bodies_and_may_only_be_used_as_part_of_a_class_member_declaration_property_access_or_on_the_left_hand_side_of_an_in_expression.Code(),
        Diagnostics.Property_0_is_not_accessible_outside_class_1_because_it_has_a_private_identifier.Code(),
        Diagnostics.Source_phase_imports_are_not_allowed_on_statements_that_compile_to_CommonJS_require_calls.Code(),
        Diagnostics.Source_phase_imports_are_only_supported_when_the_module_option_is_set_to_esnext_nodenext_or_preserve.Code(),
        Diagnostics.Tagged_template_expressions_are_not_permitted_in_an_optional_chain.Code(),
        Diagnostics.The_left_hand_side_of_a_for_of_statement_may_not_be_async.Code(),
        Diagnostics.The_variable_declaration_of_a_for_in_statement_cannot_have_an_initializer.Code(),
        Diagnostics.The_variable_declaration_of_a_for_of_statement_cannot_have_an_initializer.Code(),
        Diagnostics.Trailing_comma_not_allowed.Code(),
        Diagnostics.Variable_declaration_list_cannot_be_empty.Code(),
        Diagnostics.X_0_and_1_operations_cannot_be_mixed_without_parentheses.Code(),
        Diagnostics.X_0_expected.Code(),
        Diagnostics.X_0_is_not_a_valid_meta_property_for_keyword_import_Did_you_mean_meta_defer_or_source.Code(),
        Diagnostics.X_0_is_not_a_valid_meta_property_for_keyword_1_Did_you_mean_2.Code(),
        Diagnostics.X_0_list_cannot_be_empty.Code(),
        Diagnostics.X_0_modifier_already_seen.Code(),
        Diagnostics.X_0_modifier_cannot_appear_on_a_constructor_declaration.Code(),
        Diagnostics.X_0_modifier_cannot_appear_on_a_module_or_namespace_element.Code(),
        Diagnostics.X_0_modifier_cannot_appear_on_a_parameter.Code(),
        Diagnostics.X_0_modifier_cannot_appear_on_class_elements_of_this_kind.Code(),
        Diagnostics.X_0_modifier_cannot_be_used_here.Code(),
        Diagnostics.X_0_modifier_must_precede_1_modifier.Code(),
        Diagnostics.X_0_declarations_can_only_be_declared_inside_a_block.Code(),
        Diagnostics.X_0_declarations_must_be_initialized.Code(),
        Diagnostics.X_extends_clause_already_seen.Code(),
        Diagnostics.X_let_is_not_allowed_to_be_used_as_a_name_in_let_or_const_declarations.Code(),
        Diagnostics.Class_constructor_may_not_be_a_generator.Code(),
        Diagnostics.Class_constructor_may_not_be_an_accessor.Code(),
        Diagnostics.X_await_expressions_are_only_allowed_within_async_functions_and_at_the_top_levels_of_modules.Code(),
        Diagnostics.X_await_using_statements_are_only_allowed_within_async_functions_and_at_the_top_levels_of_modules.Code(),
        Diagnostics.Private_field_0_must_be_declared_in_an_enclosing_class.Code(),
        // Type errors
        Diagnostics.This_condition_will_always_return_0_since_JavaScript_compares_objects_by_reference_not_value.Code());
}
