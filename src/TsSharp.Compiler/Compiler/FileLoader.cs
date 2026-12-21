// Ported from TypeScript v7.1.2: tsc/internal/compiler/fileloader.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.EventTracing;
using TsSharp.Module;
using TsSharp.NativePath;
using TsSharp.PackageJsonParsing;
using TsSharp.Parsing;

using TsSharp.TsOptions;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.Compiling;

/// <summary>Go: <c>compiler.libResolution</c>.</summary>
internal sealed class libResolution
{
    internal string libraryName;
    internal ResolvedModule resolution;
    internal DiagAndArgs[] trace;
}

/// <summary>Go: <c>compiler.LibFile</c>.</summary>
public sealed class LibFile
{
    public string Name;
    internal RootedFilePath path;
    internal PathKey pathKey;
    public bool Replaced;
}

/// <summary>Go: <c>compiler.sourceFileFromReferenceDiagnostic</c>.</summary>
internal sealed class sourceFileFromReferenceDiagnostic
{
    internal Message message;
    internal string[] args;
}

/// <summary>Go: <c>compiler.fileLoader</c>.</summary>
internal sealed class fileLoader
{
    internal ProgramConfig opts;
    internal CompilerHost host;
    internal Tracing tracing;
    internal IResolver resolver;
    internal RootedDirectoryPath defaultLibraryPath;
    internal CaseSensitivity caseSensitivity;
    internal string[][] supportedExtensions;
    internal string[][] supportedExtensionsWithJsonIfResolveJsonModule;

    internal filesParser filesParser;
    internal List<parseTask> rootTasks;

    internal int totalFileCount; // Go: atomic.Int32
    internal int libFileCount; // Go: atomic.Int32

    internal readonly Lock factoryMu = new();
    internal readonly NodeFactory factory = new();

    internal projectReferenceFileMapperBuilder projectReferences;

    internal readonly SyncMap<string, LibFile> pathForLibFileCache = new();
    internal readonly SyncMap<PathKey, libResolution> pathForLibFileResolutions = new();

    // contentMapperMu guards the content-mapper bookkeeping below, which is written concurrently as
    // content-mapped files are parsed across worker threads.
    internal readonly Lock contentMapperMu = new();
    internal Dictionary<Mapper, int> contentMapperFailures;
    internal readonly Set<Mapper> contentMapperUnavailableSet = new();
    internal List<Diagnostic> contentMapperDiagnostics;
    internal readonly Lock moduleResolutionErrorOnce = new();
    internal bool moduleResolutionErrorSet;
    internal Exception moduleResolutionError;

    internal const string externalHelpersModuleNameText = "tslib"; // TODO(jakebailey): dedupe

    /// <summary>Go: <c>(*fileLoader).toPath</c>.</summary>
    internal PathKey toPath(RootedPath file) => caseSensitivity.PathKey(file);

    /// <summary>Go: <c>(*fileLoader).addRootTask</c>.</summary>
    internal void addRootTask(RootedFilePath fileName, LibFile libFile, FileIncludeReason includeReason)
    {
        if (opts.Config.CompilerOptions().AllowNonTsExtensions.IsTrue() || fileName.HasExtension())
        {
            rootTasks.Add(new parseTask
            {
                normalizedFilePath = fileName,
                path = caseSensitivity.PathKey(fileName.AsPath()),
                libFile = libFile,
                includeReason = includeReason,
            });
        }
    }

    /// <summary>Go: <c>(*fileLoader).addRootFileTask</c>.</summary>
    internal void addRootFileTask(RootedFilePath fileName, string referenceText, LibFile libFile, FileIncludeReason includeReason)
    {
        var (resolvedFile, resolvedPath, diagnostic) = getSourceFileFromReference(fileName, referenceText);
        var rootTask = new parseTask
        {
            normalizedFilePath = resolvedFile,
            path = resolvedPath,
            libFile = libFile,
            includeReason = includeReason,
        };
        if (diagnostic != null)
        {
            rootTask.normalizedFilePath = fileName;
            rootTask.path = caseSensitivity.PathKey(fileName.AsPath());
            rootTask.failedLookup = true;
            rootTask.result = new parseTaskResult();
            rootTask.result.processingDiagnostics =
            [
                new processingDiagnostic
                {
                    kind = processingDiagnosticKind.ExplainingFileInclude,
                    explanation = new includeExplainingDiagnostic
                    {
                        diagnosticReason = includeReason,
                        message = diagnostic.message,
                        args = diagnostic.args,
                    },
                },
            ];
        }
        rootTasks.Add(rootTask);
    }

    /// <summary>Go: <c>(*fileLoader).addAutomaticTypeDirectiveTasks</c>.</summary>
    internal void addAutomaticTypeDirectiveTasks()
    {
        var containingFileName = opts.Config.BaseDirectory().ResolveFile(ModuleUtil.InferredTypesContainingFile);
        rootTasks.Add(new parseTask
        {
            normalizedFilePath = containingFileName,
            path = caseSensitivity.PathKey(containingFileName.AsPath()),
            isForAutomaticTypeDirective = true,
        });
    }

    /// <summary>Go: <c>(*fileLoader).resolveAutomaticTypeDirectives</c>.</summary>
    internal (List<resolvedRef> toParse, Dictionary<ModeAwareCacheKey, ResolvedTypeReferenceDirective> typeResolutionsInFile, List<DiagAndArgs> typeResolutionsTrace, List<processingDiagnostic> pDiagnostics)
        resolveAutomaticTypeDirectives(Context ctx, RootedFilePath containingFileName)
    {
        List<resolvedRef> toParse = null;
        Dictionary<ModeAwareCacheKey, ResolvedTypeReferenceDirective> typeResolutionsInFile = null;
        List<DiagAndArgs> typeResolutionsTrace = null;
        List<processingDiagnostic> pDiagnostics = null;
        var automaticTypeDirectiveNames = ModuleUtil.GetAutomaticTypeDirectiveNames(opts.Config.CompilerOptions(), opts.Config.BaseDirectory(), host.FS());
        if (automaticTypeDirectiveNames is { Length: > 0 })
        {
            toParse = new List<resolvedRef>(automaticTypeDirectiveNames.Length);
            typeResolutionsInFile = new Dictionary<ModeAwareCacheKey, ResolvedTypeReferenceDirective>(automaticTypeDirectiveNames.Length);
            foreach (var name in automaticTypeDirectiveNames)
            {
                if (ctx.Err() != null)
                {
                    break;
                }
                // Under node16/nodenext module resolution, load `types`/ata include names as cjs resolution results by passing an `undefined` mode.
                // Under bundler module resolution, this also triggers the "import" condition to be used.
                var resolutionMode = ResolutionMode.None;
                var (resolved, trace) = resolver.ResolveTypeReferenceDirective(name, containingFileName, resolutionMode, null);
                Action traceDone = null;
                if (tracing != null)
                {
                    traceDone = tracing.Push(Phase.Program, "processTypeReferenceDirective", new Dictionary<string, object> { ["directive"] = name, ["hasResolved"] = resolved.IsResolved(), ["refKind"] = (int)fileIncludeKind.AutomaticTypeDirectiveFile }, false);
                }
                typeResolutionsInFile[new ModeAwareCacheKey(name, resolutionMode)] = resolved;
                if (trace != null)
                {
                    (typeResolutionsTrace ??= []).AddRange(trace);
                }
                if (resolved.IsResolved())
                {
                    toParse.Add(new resolvedRef
                    {
                        fileName = resolved.ResolvedFileName,
                        path = resolved.ResolvedPath,
                        increaseDepth = resolved.IsExternalLibraryImport,
                        elideOnDepth = false,
                        includeReason = new FileIncludeReason
                        {
                            kind = fileIncludeKind.AutomaticTypeDirectiveFile,
                            automaticTypeDirective = new automaticTypeDirectiveFileData { typeReference = name, packageId = resolved.PackageId },
                        },
                        packageId = CompilerUtil.packageIdRef(resolved.PackageId),
                    });
                }
                else
                {
                    (pDiagnostics ??= []).Add(new processingDiagnostic
                    {
                        kind = processingDiagnosticKind.ExplainingFileInclude,
                        explanation = new includeExplainingDiagnostic
                        {
                            diagnosticReason = new FileIncludeReason
                            {
                                kind = fileIncludeKind.AutomaticTypeDirectiveFile,
                                automaticTypeDirective = new automaticTypeDirectiveFileData { typeReference = name },
                            },
                            message = Diagnostics.Cannot_find_type_definition_file_for_0,
                            args = [name],
                        },
                    });
                }
                traceDone?.Invoke();
            }
        }
        return (toParse, typeResolutionsInFile, typeResolutionsTrace, pDiagnostics);
    }

    /// <summary>Go: <c>(*fileLoader).addProjectReferenceTasks</c>.</summary>
    internal void addProjectReferenceTasks(Context ctx, bool singleThreaded)
    {
        projectReferences = new projectReferenceFileMapperBuilder
        {
            mapper = new projectReferenceFileMapper
            {
                config = opts.Config,
                useSourceOfProjectReference = opts.canUseProjectReferenceSource(),
            },
            host = new compilerResolutionHost { host = host, baseDirectory = opts.Config.BaseDirectory() },
        };
        var projectReferencePaths = opts.Config.ResolvedProjectReferencePaths();
        if (projectReferencePaths is not { Length: > 0 })
        {
            return;
        }

        var parser = new projectReferenceParser
        {
            loader = this,
            wg = CoreUtil.NewWorkGroup(CoreUtil.WorkGroupConcurrency(singleThreaded)),
        };
        var rootTasks = CompilerUtil.createProjectReferenceParseTasks(projectReferencePaths);
        parser.parse(ctx, rootTasks);
    }

    /// <summary>Go: <c>(*fileLoader).sortLibs</c>.</summary>
    internal void sortLibs(List<SourceFile> libFiles)
    {
        GoSort.SortStableFunc(libFiles, (f1, f2) => getDefaultLibFilePriority(f1).CompareTo(getDefaultLibFilePriority(f2)));
    }

    /// <summary>Go: <c>(*fileLoader).getDefaultLibFilePriority</c>.</summary>
    internal int getDefaultLibFilePriority(SourceFile a)
    {
        var (relative, ok) = a.FileName().RelativeTo(defaultLibraryPath);
        if (ok && !relative.IsEmpty)
        {
            string basename = relative.BaseName();
            if (basename == "lib.d.ts" || basename == "lib.es6.d.ts")
            {
                return 0;
            }
            string name = basename.StartsWith("lib.", StringComparison.Ordinal) ? basename[4..] : basename;
            if (name.EndsWith(".d.ts", StringComparison.Ordinal))
            {
                name = name[..^5];
            }
            int index = Array.IndexOf(TsOptionsUtil.Libs, name);
            if (index != -1)
            {
                return index + 1;
            }
        }
        return TsOptionsUtil.Libs.Length + 2;
    }

    /// <summary>Go: <c>(*fileLoader).loadSourceFileMetaData</c>.</summary>
    internal SourceFileMetaData loadSourceFileMetaData(RootedFilePath fileName)
    {
        if (opts.SkipModuleResolution)
        {
            return new SourceFileMetaData
            {
                ImpliedNodeFormat = AstUtil.GetImpliedNodeFormatForFile(fileName, ""),
            };
        }

        var packageJsonScope = resolver.GetResolutionData().NewResolver(projectReferences.host).GetPackageScopeForPath(fileName.Directory());
        var moduleResolutionKind = opts.Config.CompilerOptions().GetModuleResolutionKind();

        string packageJsonType = "";
        RootedDirectoryPath packageJsonDirectory = default;
        if (packageJsonScope.Exists())
        {
            packageJsonDirectory = packageJsonScope.PackageDirectory.AsDirectoryPath();
            var (value, ok) = packageJsonScope.Contents.Type.GetValue();
            if (ok)
            {
                if (!fileName.ExtensionIsOneOf([TsPathUtil.ExtensionMts, TsPathUtil.ExtensionCts, TsPathUtil.ExtensionMjs, TsPathUtil.ExtensionCjs]) &&
                    ModuleResolutionKind.Node16 <= moduleResolutionKind && moduleResolutionKind <= ModuleResolutionKind.NodeNext || fileName.ContainsLowercaseDirectorySequence("/node_modules/"))
                {
                    packageJsonType = value;
                }
            }
        }

        var impliedNodeFormat = AstUtil.GetImpliedNodeFormatForFile(fileName, packageJsonType);
        return new SourceFileMetaData
        {
            PackageJsonType = packageJsonType,
            PackageJsonDirectory = packageJsonDirectory,
            ImpliedNodeFormat = impliedNodeFormat,
        };
    }

    /// <summary>Go: <c>(*fileLoader).parseSourceFile</c>.</summary>
    internal SourceFile parseSourceFile(Context ctx, parseTask t)
    {
        if (ctx.Err() != null)
        {
            return null;
        }
        Action traceDone = tracing?.Push(Phase.Parse, "createSourceFile", new Dictionary<string, object> { ["path"] = t.normalizedFilePath.AsString() }, true);
        try
        {
            var options = projectReferences.getCompilerOptionsForFile(t);
            var parseOptions = new SourceFileParseOptions
            {
                FileName = t.normalizedFilePath,
                PathKey = t.path,
                ExternalModuleIndicatorOptions = AstUtil.GetExternalModuleIndicatorOptions(t.normalizedFilePath, options, t.result.metadata),
            };
            var config = projectReferences.getContentMapperConfigForSource(t.path);
            var mapper = config.GetContentMapperForFileName(t.normalizedFilePath);
            if (mapper != null)
            {
                return parseContentMappedFile(parseOptions, config, mapper);
            }
            return host.GetSourceFile(parseOptions);
        }
        finally
        {
            traceDone?.Invoke();
        }
    }

    /// <summary>
    /// Go: <c>(*fileLoader).parseContentMappedFile</c> — produces a content-mapped virtual source file via the host's
    /// content mapper, preserving the original file name and retaining the untransformed text on the source file.
    /// It returns null only if the file cannot be read.
    /// </summary>
    internal SourceFile parseContentMappedFile(SourceFileParseOptions opts, ParsedCommandLine config, Mapper mapper)
    {
        string label = mapper.DiagnosticName();
        string transformIdentity = getContentMapperTransformIdentity(mapper, config.CompilerOptions());
        if (contentMapperUnavailable(mapper))
        {
            // The mapper failed initialization or exceeded its failure budget; add the file empty without re-reporting.
            return emptyContentMappedFile(opts, mapper.Identity(), transformIdentity);
        }
        var (files, err) = host.GetContentMappedSourceFiles(opts, mapper);
        if (err != null)
        {
            var sourceFile = emptyContentMappedFile(opts, mapper.Identity(), transformIdentity);
            if (ReferenceEquals(err, ContentMapperUtil.ErrProjectUnavailable))
            {
                var (file, loc) = TsOptionsUtil.GetContentMapperDiagnosticLocation(config, mapper);
                recordContentMapperUnavailable(mapper, AstUtil.NewDiagnostic(file, loc, Diagnostics.Content_mappers_require_the_runExternalCode_command_line_flag_to_be_enabled));
                return sourceFile;
            }
            if (CompilerUtil.errorsAs<TransformError>(err) is { Kind: TransformErrorKind.Initialize } transformError)
            {
                recordContentMapperUnavailable(mapper, CompilerUtil.ContentMapperInitializationDiagnostic(label, transformError));
                return sourceFile;
            }
            if (recordContentMapperFailure(mapper, label))
            {
                Diagnostic diagnostic;
                if (CompilerUtil.errorsAs<TsSharp.SpanMapping.MappingError>(err) is { } problem)
                {
                    diagnostic = CompilerUtil.contentMapperMappingDiagnostic(sourceFile, label, problem);
                }
                else
                {
                    diagnostic = CompilerUtil.contentMapperTransformDiagnostic(sourceFile, label, err);
                }
                sourceFile.SetDiagnostics([.. sourceFile.Diagnostics() ?? [], diagnostic]);
            }
            return sourceFile;
        }
        return files.Canonical;
    }

    /// <summary>
    /// Go: <c>(*fileLoader).getContentMapperTransformIdentity</c>. emptyContentMappedFile produces an empty TypeScript
    /// source file for a content-mapped file whose transform could not be used.
    /// </summary>
    internal string getContentMapperTransformIdentity(Mapper mapper, CompilerOptions options)
    {
        var project = host.ContentMapperProject();
        if (project != null)
        {
            var (identity, err) = project.Identity(mapper);
            if (err == null)
            {
                return identity;
            }
        }
        var hash = mapper.TransformIdentity(options);
        // Go: fmt.Sprintf("%x", xxh3.Uint128.Bytes()) — big-endian hi then lo.
        return hash.Hi.ToString("x16", System.Globalization.CultureInfo.InvariantCulture) + hash.Lo.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Go: <c>(*fileLoader).emptyContentMappedFile</c>.</summary>
    internal SourceFile emptyContentMappedFile(SourceFileParseOptions opts, string mapperIdentity, string transformIdentity)
    {
        var (content, _) = host.FS().ReadFile(opts.FileName);
        var sourceFile = ParserUtil.ParseSourceFile(opts, "", ScriptKind.TS);
        sourceFile.SetContentMapperInfo(new ContentMapperSourceFileInfo
        {
            ContentMapper = mapperIdentity,
            TransformIdentity = transformIdentity,
            ParseOptions = opts,
            VirtualFileName = opts.FileName.AppendSuffix(TsPathUtil.ExtensionTs),
            OriginalText = content ?? "",
        });
        return sourceFile;
    }

    /// <summary>Go: <c>(*fileLoader).contentMapperUnavailable</c> — whether mapper could not run or exceeded its failure budget.</summary>
    internal bool contentMapperUnavailable(Mapper mapper)
    {
        if (mapper == null)
        {
            return false;
        }
        lock (contentMapperMu)
        {
            return contentMapperUnavailableSet.Has(mapper) ||
                (contentMapperFailures != null && contentMapperFailures.TryGetValue(mapper, out int failures) && failures >= CompilerUtil.maxContentMapperFailures);
        }
    }

    /// <summary>Go: <c>(*fileLoader).recordContentMapperUnavailable</c>.</summary>
    internal void recordContentMapperUnavailable(Mapper mapper, Diagnostic diagnostic)
    {
        lock (contentMapperMu)
        {
            if (contentMapperUnavailableSet.Has(mapper))
            {
                return;
            }
            contentMapperUnavailableSet.Add(mapper);
            (contentMapperDiagnostics ??= []).Add(diagnostic);
        }
    }

    /// <summary>
    /// Go: <c>(*fileLoader).recordContentMapperFailure</c> — counts a transform failure for mapper. It returns whether the
    /// failure should be reported for this file (false once the mapper is already disabled).
    /// </summary>
    internal bool recordContentMapperFailure(Mapper mapper, string label)
    {
        lock (contentMapperMu)
        {
            contentMapperFailures ??= new Dictionary<Mapper, int>(ReferenceEqualityComparer.Instance);
            contentMapperFailures.TryGetValue(mapper, out int failures);
            if (failures >= CompilerUtil.maxContentMapperFailures)
            {
                return false;
            }
            failures++;
            contentMapperFailures[mapper] = failures;
            if (failures >= CompilerUtil.maxContentMapperFailures)
            {
                (contentMapperDiagnostics ??= []).Add(AstUtil.NewCompilerDiagnostic(
                    Diagnostics.The_content_mapper_0_failed_1_times_and_will_not_be_used,
                    label,
                    CompilerUtil.maxContentMapperFailures));
            }
            return true;
        }
    }

    /// <summary>Go: <c>(*fileLoader).isSupportedExtension</c>.</summary>
    internal bool isSupportedExtension(PathKey canonicalFileName)
    {
        var config = projectReferences.getContentMapperConfigForSource(canonicalFileName);
        if (config != opts.Config)
        {
            var extensions = TsOptionsUtil.GetSupportedExtensionsWithJsonIfResolveJsonModule(config.CompilerOptions(), TsOptionsUtil.GetSupportedExtensions(config.CompilerOptions(), config.ContentMapperExtensions()));
            return CompilerUtil.anyExtensionGroupMatches(extensions, canonicalFileName);
        }
        return CompilerUtil.anyExtensionGroupMatches(supportedExtensionsWithJsonIfResolveJsonModule, canonicalFileName);
    }

    /// <summary>Go: <c>(*fileLoader).getSourceFileFromReference</c>.</summary>
    internal (RootedFilePath fileName, PathKey path, sourceFileFromReferenceDiagnostic diagnostic) getSourceFileFromReference(RootedFilePath fileName, string referenceText)
    {
        var options = opts.Config.CompilerOptions();
        bool allowNonTsExtensions = options.AllowNonTsExtensions.IsTrue();
        string diagnosticFileName = TsPathUtil.NormalizeSlashes(referenceText);

        if (NativePathUtil.IsNetworkPath(fileName.AsString()))
        {
            return (default, default, new sourceFileFromReferenceDiagnostic { message = Diagnostics.Network_path_0_is_not_supported, args = [diagnosticFileName] });
        }

        if (fileName.HasExtension())
        {
            var canonicalFileName = caseSensitivity.PathKey(fileName.AsPath());
            if (!allowNonTsExtensions && !isSupportedExtension(canonicalFileName))
            {
                if (canonicalFileName.HasJSFileExtension())
                {
                    return (default, default, new sourceFileFromReferenceDiagnostic { message = Diagnostics.File_0_is_a_JavaScript_file_Did_you_mean_to_enable_the_allowJs_option, args = [diagnosticFileName] });
                }
                return (default, default, new sourceFileFromReferenceDiagnostic { message = Diagnostics.File_0_has_an_unsupported_extension_The_only_supported_extensions_are_1, args = [diagnosticFileName, "'" + string.Join("', '", CompilerUtil.flatten(supportedExtensions)) + "'"] });
            }

            if (!host.FS().FileExists(fileName))
            {
                return (default, default, new sourceFileFromReferenceDiagnostic { message = Diagnostics.File_0_not_found, args = [diagnosticFileName] });
            }
            return (fileName, canonicalFileName, null);
        }

        if (allowNonTsExtensions && host.FS().FileExists(fileName))
        {
            return (fileName, caseSensitivity.PathKey(fileName.AsPath()), null);
        }

        if (allowNonTsExtensions)
        {
            return (default, default, new sourceFileFromReferenceDiagnostic { message = Diagnostics.File_0_not_found, args = [diagnosticFileName] });
        }

        foreach (var ext in supportedExtensions[0])
        {
            var candidate = fileName.AppendSuffix(ext);
            if (host.FS().FileExists(candidate))
            {
                return (candidate, caseSensitivity.PathKey(candidate.AsPath()), null);
            }
        }

        return (default, default, new sourceFileFromReferenceDiagnostic { message = Diagnostics.Could_not_resolve_the_path_0_with_the_extensions_Colon_1, args = [diagnosticFileName, "'" + string.Join("', '", CompilerUtil.flatten(supportedExtensions)) + "'"] });
    }

    /// <summary>Go: <c>(*fileLoader).resolveTripleslashPathReference</c>.</summary>
    internal (resolvedRef? @ref, processingDiagnostic diagnostic) resolveTripleslashPathReference(string moduleName, RootedFilePath containingFile, int index)
    {
        var normalizedFileName = containingFile.Directory().ResolveFile(moduleName);
        var containingPath = caseSensitivity.PathKey(containingFile.AsPath());
        var includeReason = CompilerUtil.newReferencedFileIncludeReason(fileIncludeKind.ReferenceFile, containingPath, index, syntheticImportKind.None);

        var (resolvedFileName, resolvedPath, diagnostic) = getSourceFileFromReference(normalizedFileName, moduleName);
        if (diagnostic != null)
        {
            return (null, new processingDiagnostic
            {
                kind = processingDiagnosticKind.ExplainingFileInclude,
                explanation = new includeExplainingDiagnostic
                {
                    diagnosticReason = includeReason,
                    message = diagnostic.message,
                    args = diagnostic.args,
                },
            });
        }
        if (containingPath == resolvedPath)
        {
            return (null, new processingDiagnostic
            {
                kind = processingDiagnosticKind.ExplainingFileInclude,
                explanation = new includeExplainingDiagnostic
                {
                    diagnosticReason = includeReason,
                    message = Diagnostics.A_file_cannot_have_a_reference_to_itself,
                },
            });
        }

        return (new resolvedRef
        {
            fileName = resolvedFileName,
            path = resolvedPath,
            includeReason = includeReason,
        }, null);
    }

    /// <summary>Go: <c>(*fileLoader).resolveTypeReferenceDirectives</c>.</summary>
    internal void resolveTypeReferenceDirectives(Context ctx, parseTask t)
    {
        var file = t.file;
        if (file.TypeReferenceDirectives is not { Count: > 0 })
        {
            return;
        }
        Action traceDone0 = tracing?.Push(Phase.Program, "resolveTypeReferenceDirectiveNamesWorker", new Dictionary<string, object> { ["containingFileName"] = file.FileName() }, false);
        try
        {
            var meta = t.result.metadata;

            var typeResolutionsInFile = new Dictionary<ModeAwareCacheKey, ResolvedTypeReferenceDirective>(file.TypeReferenceDirectives.Count);
            List<DiagAndArgs> typeResolutionsTrace = null;
            for (int index = 0; index < file.TypeReferenceDirectives.Count; index++)
            {
                var @ref = file.TypeReferenceDirectives[index];
                if (ctx.Err() != null)
                {
                    break;
                }
                var (redirect, fileName) = projectReferences.getRedirectForResolution(file);
                var resolutionMode = CompilerUtil.getModeForTypeReferenceDirectiveInFile(@ref, file, meta, ModuleUtil.GetCompilerOptionsWithRedirect(opts.Config.CompilerOptions(), redirect));
                var (resolved, trace) = resolver.ResolveTypeReferenceDirective(@ref.FileName, fileName, resolutionMode, redirect);
                Action traceDone = null;
                if (tracing != null)
                {
                    traceDone = tracing.Push(Phase.Program, "processTypeReferenceDirective", new Dictionary<string, object> { ["directive"] = @ref.FileName, ["hasResolved"] = resolved.IsResolved(), ["refKind"] = (int)fileIncludeKind.TypeReferenceDirective, ["refPath"] = t.path.AsString() }, false);
                }
                typeResolutionsInFile[new ModeAwareCacheKey(@ref.FileName, resolutionMode)] = resolved;
                var includeReason = CompilerUtil.newReferencedFileIncludeReason(fileIncludeKind.TypeReferenceDirective, t.path, index, syntheticImportKind.None);
                if (trace != null)
                {
                    (typeResolutionsTrace ??= []).AddRange(trace);
                }

                if (resolved.IsResolved())
                {
                    t.addSubTask(new resolvedRef
                    {
                        fileName = resolved.ResolvedFileName,
                        path = resolved.ResolvedPath,
                        increaseDepth = resolved.IsExternalLibraryImport,
                        elideOnDepth = false,
                        includeReason = includeReason,
                        packageId = CompilerUtil.packageIdRef(resolved.PackageId),
                    }, null);
                }
                else
                {
                    (t.result.processingDiagnostics ??= []).Add(new processingDiagnostic
                    {
                        kind = processingDiagnosticKind.UnknownReference,
                        reason = includeReason,
                    });
                }
                traceDone?.Invoke();
            }

            t.result.typeResolutionsInFile = typeResolutionsInFile;
            t.result.typeResolutionsTrace = typeResolutionsTrace;
        }
        finally
        {
            traceDone0?.Invoke();
        }
    }

    /// <summary>Go: <c>(*fileLoader).resolveImportsAndModuleAugmentations</c>.</summary>
    internal void resolveImportsAndModuleAugmentations(Context ctx, parseTask t)
    {
        Action traceDone0 = tracing?.Push(Phase.Program, "resolveModuleNamesWorker", new Dictionary<string, object> { ["containingFileName"] = t.file.FileName() }, false);
        try
        {
            resolveImportsAndModuleAugmentationsWorker(ctx, t);
        }
        finally
        {
            traceDone0?.Invoke();
        }
    }

    private void resolveImportsAndModuleAugmentationsWorker(Context ctx, parseTask t)
    {
        var file = t.file;
        var meta = t.result.metadata;
        var imports = file.Imports() ?? [];

        var moduleNames = new List<Node>(imports.Length + (file.ModuleAugmentations?.Count ?? 0) + 2);

        bool isJavaScriptFile = AstUtil.IsSourceFileJS(file);
        bool isExternalModuleFile = AstUtil.IsExternalModule(file);

        var (redirect, fileName) = projectReferences.getRedirectForResolution(file);
        var optionsForFile = ModuleUtil.GetCompilerOptionsWithRedirect(opts.Config.CompilerOptions(), redirect);
        if (isJavaScriptFile || (!file.IsDeclarationFile && (optionsForFile.GetIsolatedModules() || isExternalModuleFile)))
        {
            if (optionsForFile.ImportHelpers.IsTrue())
            {
                var specifier = createSyntheticImport(externalHelpersModuleNameText, file);
                moduleNames.Add(specifier);
                t.result.importHelpersImportSpecifier = specifier;
            }
        }

        if (isJavaScriptFile || file.ScriptKind == ScriptKind.TSX)
        {
            string jsxImport = AstUtil.GetJSXRuntimeImport(AstUtil.GetJSXImplicitImportBase(optionsForFile, file), optionsForFile);
            if (!string.IsNullOrEmpty(jsxImport))
            {
                var specifier = createSyntheticImport(jsxImport, file);
                moduleNames.Add(specifier);
                t.result.jsxRuntimeImportSpecifier = new jsxRuntimeImportSpecifier
                {
                    moduleReference = jsxImport,
                    specifier = specifier,
                };
            }
        }

        int importsStart = moduleNames.Count;

        moduleNames.AddRange(imports);
        foreach (var imp in file.ModuleAugmentations ?? [])
        {
            if (imp.Kind == Kind.StringLiteral)
            {
                moduleNames.Add(imp);
            }
            // Do nothing if it's an Identifier; we don't need to do module resolution for `declare global`.
        }

        if (opts.SkipModuleResolution)
        {
            return;
        }

        if (moduleNames.Count != 0)
        {
            var resolutionsInFile = new Dictionary<ModeAwareCacheKey, ResolvedModule>(moduleNames.Count);
            List<DiagAndArgs> resolutionsTrace = null;

            for (int index = 0; index < moduleNames.Count; index++)
            {
                var entry = moduleNames[index];
                if (ctx.Err() != null)
                {
                    break;
                }
                string moduleName = entry.Text();
                if (moduleName == "" || AstUtil.IsSourcePhaseImport(entry.Parent))
                {
                    continue;
                }

                var mode = CompilerUtil.getModeForUsageLocation(CompilerUtil.getModuleFormatFileName(file), meta, entry, optionsForFile);
                // We know moduleName resolves to an ambient module provided that moduleName:
                // - is in the list of ambient modules locally declared in the current source file.
                if (file.AmbientModuleNames != null && file.AmbientModuleNames.Contains(moduleName))
                {
                    if (optionsForFile.TraceResolution.IsTrue())
                    {
                        (resolutionsTrace ??= []).Add(new DiagAndArgs(
                            Diagnostics.Module_0_was_resolved_as_locally_declared_ambient_module_in_file_1,
                            [moduleName, file.FileName()]));
                    }
                    resolutionsInFile[new ModeAwareCacheKey(moduleName, mode)] = new ResolvedModule();
                    continue;
                }
                var (resolvedModule, trace, err) = resolver.ResolveModuleName(moduleName, fileName, mode, redirect);
                if (err != null)
                {
                    lock (moduleResolutionErrorOnce)
                    {
                        if (!moduleResolutionErrorSet)
                        {
                            moduleResolutionErrorSet = true;
                            moduleResolutionError = err;
                        }
                    }
                }
                resolvedModule ??= new ResolvedModule();
                resolutionsInFile[new ModeAwareCacheKey(moduleName, mode)] = resolvedModule;
                if (trace != null)
                {
                    (resolutionsTrace ??= []).AddRange(trace);
                }

                if (!resolvedModule.IsResolved())
                {
                    continue;
                }

                var resolvedFileName = resolvedModule.ResolvedFileName;
                bool isFromNodeModulesSearch = resolvedModule.IsExternalLibraryImport;
                // Don't treat redirected files as JS files.
                bool isJsFile = !resolvedModule.ResolvedUsingExtraExtensions && !resolvedFileName.ExtensionIsOneOf(TsPathUtil.SupportedTSExtensionsWithJsonFlat) && projectReferences.getRedirectParsedCommandLineForResolution(AstUtil.NewHasFileName(resolvedFileName, resolvedModule.ResolvedPath)) == null;
                bool isJsFileFromNodeModules = isFromNodeModulesSearch && isJsFile && resolvedFileName.ContainsLowercaseDirectorySequence("/node_modules/");

                // add file to program only if:
                // - resolution was successful
                // - noResolve is falsy
                // - module name comes from the list of imports
                // - it's not a top level JavaScript module that exceeded the search max

                int importIndex = index - importsStart;

                bool shouldAddFile = moduleName != "" &&
                    ModuleUtil.GetResolutionDiagnostic(optionsForFile, resolvedModule, file) == null &&
                    !optionsForFile.NoResolve.IsTrue() &&
                    !(isJsFile && !optionsForFile.GetAllowJS()) &&
                    (importIndex < 0 || (importIndex < imports.Length && (AstUtil.IsInJSFile(imports[importIndex]) || (imports[importIndex].Flags & NodeFlags.JSDoc) == 0)));

                if (shouldAddFile)
                {
                    var synthetic = syntheticImportKind.None;
                    if (importIndex < 0)
                    {
                        synthetic = entry == t.result.importHelpersImportSpecifier ? syntheticImportKind.Helpers : syntheticImportKind.JSXRuntime;
                    }
                    t.addSubTask(new resolvedRef
                    {
                        fileName = resolvedFileName,
                        path = resolvedModule.ResolvedPath,
                        increaseDepth = resolvedModule.IsExternalLibraryImport,
                        elideOnDepth = isJsFileFromNodeModules,
                        includeReason = CompilerUtil.newReferencedFileIncludeReason(fileIncludeKind.Import, t.path, importIndex, synthetic),
                        packageId = CompilerUtil.packageIdRef(resolvedModule.PackageId),
                    }, null);
                }
            }

            t.result.resolutionsInFile = resolutionsInFile;
            t.result.resolutionsTrace = resolutionsTrace;
        }
    }

    /// <summary>Go: <c>(*fileLoader).createSyntheticImport</c>.</summary>
    internal Node createSyntheticImport(string text, SourceFile file)
    {
        lock (factoryMu)
        {
            return CompilerUtil.newSyntheticImport(factory, text, file);
        }
    }

    /// <summary>Go: <c>(*fileLoader).pathForLibFile</c>.</summary>
    internal LibFile pathForLibFile(string name)
    {
        var (cached, ok) = pathForLibFileCache.Load(name);
        if (ok)
        {
            return cached;
        }

        var path = defaultLibraryPath.ResolveFile(name);
        var pathKey = caseSensitivity.PathKey(path.AsPath());
        bool replaced = false;
        if (!opts.SkipModuleResolution && opts.Config.CompilerOptions().LibReplacement.IsTrue() && name != "lib.d.ts")
        {
            string libraryName = CompilerUtil.getLibraryNameFromLibFileName(name);
            var resolveFrom = CompilerUtil.getInferredLibraryNameResolveFrom(opts.Config.BaseDirectory(), name);
            var (resolution, trace) = resolveLibrary(libraryName, resolveFrom);
            if (resolution.IsResolved())
            {
                path = resolution.ResolvedFileName;
                pathKey = resolution.ResolvedPath;
                replaced = true;
            }
            pathForLibFileResolutions.LoadOrStore(caseSensitivity.PathKey(resolveFrom.AsPath()), new libResolution
            {
                libraryName = libraryName,
                resolution = resolution,
                trace = trace,
            });
        }

        var (libPath, _) = pathForLibFileCache.LoadOrStore(name, new LibFile { Name = name, path = path, pathKey = pathKey, Replaced = replaced });
        return libPath;
    }

    /// <summary>Go: <c>(*fileLoader).resolveLibrary</c>.</summary>
    internal (ResolvedModule resolved, DiagAndArgs[] trace) resolveLibrary(string libraryName, RootedFilePath resolveFrom)
    {
        Action traceDone = tracing?.Push(Phase.Program, "resolveLibrary", new Dictionary<string, object> { ["resolveFrom"] = resolveFrom.AsString() }, false);
        try
        {
            var (resolved, trace, err) = resolver.ResolveModuleName(libraryName, resolveFrom, ModuleKind.CommonJS, null);
            if (err != null)
            {
                lock (moduleResolutionErrorOnce)
                {
                    if (!moduleResolutionErrorSet)
                    {
                        moduleResolutionErrorSet = true;
                        moduleResolutionError = err;
                    }
                }
            }
            return (resolved, trace);
        }
        finally
        {
            traceDone?.Invoke();
        }
    }
}

/// <summary>Go: <c>compiler.redirectsFile</c>.</summary>
internal sealed class redirectsFile : HasFileName
{
    // Index of file at which this redirect file needs to be iterated
    internal int index;
    internal RootedFilePath fileName;
    internal PathKey path;
    internal PathKey target;

    public RootedFilePath FileName() => fileName;

    public PathKey PathKey() => path;
}

/// <summary>Go: <c>compiler.DuplicateSourceFile</c>.</summary>
public sealed class DuplicateSourceFile
{
    public SourceFileParseOptions ParseOptions;
    /// <summary>ContentMapperParseOptions are the acquire-time options for a content-mapped parse-cache entry.</summary>
    public SourceFileParseOptions ContentMapperParseOptions;
    public UInt128 Hash;
    public ScriptKind ScriptKind;
    /// <summary>ContentMapper is the identity of the content mapper that produced this file, or "" if the file is not content-mapped.</summary>
    public string ContentMapper;
    /// <summary>IsContentMapperFailureStub reports whether the file is an empty placeholder from a failed transform.</summary>
    public bool IsContentMapperFailureStub;
}

/// <summary>
/// Go: <c>compiler.processedFiles</c> (a struct embedded in Program; a class here, copied with <see cref="Clone"/> where
/// Go copies the struct).
/// </summary>
internal sealed class processedFiles
{
    internal SourceFile[] files;
    // duplicateSourceFiles tracks parsed files loaded during program construction that were later dropped from the
    // final program. Their parse-cache acquires still need to be balanced when the program is disposed.
    internal List<DuplicateSourceFile> duplicateSourceFiles;
    internal Dictionary<PathKey, SourceFile> filesByPath;
    internal projectReferenceFileMapper projectReferenceFileMapper;
    internal Set<PathKey> missingFiles = new();
    internal Dictionary<PathKey, Dictionary<ModeAwareCacheKey, ResolvedModule>> resolvedModules;
    internal Dictionary<PathKey, Dictionary<ModeAwareCacheKey, ResolvedTypeReferenceDirective>> typeResolutionsInFile;
    internal Dictionary<PathKey, SourceFileMetaData> sourceFileMetaDatas;
    internal Dictionary<PathKey, jsxRuntimeImportSpecifier> jsxRuntimeImportSpecifiers;
    internal Dictionary<PathKey, Node> importHelpersImportSpecifiers;
    internal Dictionary<PathKey, LibFile> libFiles;
    // List of present unsupported extensions
    internal Set<PathKey> sourceFilesFoundSearchingNodeModules = new();
    internal fileIncludeData fileIncludeData = new();
    // if file was included using source file and its output is actually part of program
    // this contains mapping from output to source file
    internal Dictionary<PathKey, RootedFilePath> outputFileToProjectReferenceSource;
    // Key is a file path. Value is the list of files that redirect to it (same package, different install location)
    internal Dictionary<PathKey, List<RootedFilePath>> redirectTargetsMap;
    // filesByPath for redirect files
    internal Dictionary<PathKey, redirectsFile> redirectFilesByPath;
    // Program-level diagnostics reported when a content mapper fails fatally (reported once per mapper).
    internal List<Diagnostic> contentMapperDiagnostics;
    internal bool finishedProcessing;

    /// <summary>Go's struct copy (slices and maps shared, the embedded fileIncludeData copied).</summary>
    internal processedFiles Clone()
    {
        var clone = (processedFiles)MemberwiseClone();
        clone.fileIncludeData = new fileIncludeData
        {
            fileIncludeReasons = fileIncludeData.fileIncludeReasons,
            processingDiagnostics = fileIncludeData.processingDiagnostics == null ? null : new List<processingDiagnostic>(fileIncludeData.processingDiagnostics),
        };
        return clone;
    }
}

/// <summary>Go: <c>compiler.compilerResolutionHost</c>.</summary>
internal sealed class compilerResolutionHost : IResolutionHost
{
    internal CompilerHost host;
    internal RootedDirectoryPath baseDirectory;

    public IFS FS() => host.FS();

    public RootedDirectoryPath GetCurrentDirectory() => baseDirectory;
}

/// <summary>Go: <c>compiler.jsxRuntimeImportSpecifier</c>.</summary>
internal sealed class jsxRuntimeImportSpecifier
{
    internal string moduleReference;
    internal Node specifier;
}

public static partial class CompilerUtil
{
    /// <summary>
    /// maxContentMapperFailures is the number of transform failures a single content mapper may accumulate before it
    /// is disabled for the rest of the program.
    /// </summary>
    internal const int maxContentMapperFailures = 5;

    /// <summary>Go: <c>compiler.processAllProgramFiles</c>.</summary>
    internal static (processedFiles files, ResolutionData resolutionData, Exception err) processAllProgramFiles(
        Context ctx,
        ProgramOptions opts,
        bool singleThreaded)
    {
        var compilerOptions = opts.Config.CompilerOptions();
        var rootFiles = opts.Config.FileNames() ?? [];
        var supportedExtensions = TsOptionsUtil.GetSupportedExtensions(compilerOptions, opts.Config.ContentMapperExtensions());
        var supportedExtensionsWithJsonIfResolveJsonModule = TsOptionsUtil.GetSupportedExtensionsWithJsonIfResolveJsonModule(compilerOptions, supportedExtensions);
        int maxNodeModuleJsDepth = 0;
        if (opts.Config.CompilerOptions().MaxNodeModuleJsDepth is { } p)
        {
            maxNodeModuleJsDepth = p;
        }
        var loader = new fileLoader
        {
            opts = opts.ProgramConfig,
            host = opts.Host,
            tracing = opts.Tracing,
            defaultLibraryPath = opts.Host.DefaultLibraryPath(),
            caseSensitivity = opts.Host.FS().CaseSensitivity(),
            filesParser = new filesParser
            {
                wg = CoreUtil.NewWorkGroup(CoreUtil.WorkGroupConcurrency(singleThreaded)),
                maxDepth = maxNodeModuleJsDepth,
            },
            rootTasks = new List<parseTask>(rootFiles.Length + (compilerOptions.Lib?.Length ?? 0)),
            supportedExtensions = supportedExtensions,
            supportedExtensionsWithJsonIfResolveJsonModule = supportedExtensionsWithJsonIfResolveJsonModule,
        };
        loader.addProjectReferenceTasks(ctx, singleThreaded);
        if (ctx.Err() is { } err0)
        {
            return (null, null, err0);
        }
        var (projectReferenceSources, projectReferenceExtensions) = loader.projectReferences.mapper.contentMappedSources();
        var resolverOptions = new ResolverOptions
        {
            Host = loader.projectReferences.host,
            CompilerOptions = compilerOptions,
            TypingsLocation = opts.TypingsLocation,
            ProjectName = opts.ProjectName,
            ContentMappers = new ContentMapperResolution
            {
                Extensions = opts.Config.ContentMapperExtensions(),
                FileMatcher = opts.Config.ContentMapperFileMatcher(),
                ProjectReferenceSources = projectReferenceSources,
                ProjectReferenceExtensions = projectReferenceExtensions,
            },
        };
        if (opts.CreateModuleResolver != null)
        {
            loader.resolver = opts.CreateModuleResolver(resolverOptions);
        }
        else
        {
            loader.resolver = ModuleUtil.NewResolver(resolverOptions);
        }
        Action traceDone = opts.Tracing?.Push(Phase.Program, "processRootFiles", new Dictionary<string, object> { ["count"] = rootFiles.Length }, false);
        try
        {
            for (int index = 0; index < rootFiles.Length; index++)
            {
                if (ctx.Err() != null)
                {
                    break;
                }
                loader.addRootFileTask(rootFiles[index], opts.Config.RootFileNameForDiagnostic(index), null, new FileIncludeReason { kind = fileIncludeKind.RootFile, index = index });
            }
            if (rootFiles.Length > 0 && compilerOptions.NoLib.IsFalseOrUnknown())
            {
                if (compilerOptions.Lib == null)
                {
                    string name = TsOptionsUtil.GetDefaultLibFileName(compilerOptions);
                    var libFile = loader.pathForLibFile(name);
                    loader.addRootTask(libFile.path, libFile, new FileIncludeReason { kind = fileIncludeKind.LibFile, isDefaultLib = true });
                }
                else
                {
                    for (int index = 0; index < compilerOptions.Lib.Length; index++)
                    {
                        var (name, ok) = TsOptionsUtil.GetLibFileName(compilerOptions.Lib[index]);
                        if (ok)
                        {
                            var libFile = loader.pathForLibFile(name);
                            loader.addRootTask(libFile.path, libFile, new FileIncludeReason { kind = fileIncludeKind.LibFile, index = index });
                        }
                        // !!! error on unknown name
                    }
                }
            }

            if (rootFiles.Length > 0 && !opts.SkipModuleResolution)
            {
                loader.addAutomaticTypeDirectiveTasks();
            }

            loader.filesParser.parse(ctx, loader, loader.rootTasks);
            if (ctx.Err() is { } err1)
            {
                return (null, null, err1);
            }

            return (loader.filesParser.getProcessedFiles(ctx, loader), loader.resolver.GetResolutionData(), loader.moduleResolutionError);
        }
        finally
        {
            traceDone?.Invoke();
        }
    }

    /// <summary>Go: <c>compiler.contentMapperTransformDiagnostic</c>.</summary>
    internal static Diagnostic contentMapperTransformDiagnostic(SourceFile file, string label, Exception err)
    {
        if (errorsAs<SupplementalFileCollisionError>(err) is { } collision)
        {
            return contentMapperTransformDiagnosticChain(file, label, Diagnostics.Content_mapper_supplemental_output_file_0_conflicts_with_an_existing_file, collision.FileName);
        }
        if (errorsAs<TransformError>(err) is { } transformError)
        {
            switch (transformError.Kind)
            {
                case TransformErrorKind.Initialize:
                    if (errorsAs<InitializeError>(transformError) is { } initializeError)
                    {
                        switch (initializeError.Kind)
                        {
                            case InitializeErrorKind.PositionEncoding:
                                return contentMapperTransformDiagnosticChain(file, label, Diagnostics.The_content_mapper_selected_unsupported_position_encoding_0, initializeError.PositionEncoding);
                            case InitializeErrorKind.EmptyDiagnosticSource:
                                return contentMapperTransformDiagnosticChain(file, label, Diagnostics.The_content_mapper_diagnostic_source_must_not_be_empty);
                            case InitializeErrorKind.ReservedDiagnosticSource:
                                return contentMapperTransformDiagnosticChain(file, label, Diagnostics.The_content_mapper_diagnostic_source_0_is_reserved_by_TypeScript, initializeError.DiagnosticSource);
                        }
                    }
                    return contentMapperTransformDiagnosticChain(file, label, Diagnostics.The_content_mapper_process_could_not_be_started_or_initialized);
                case TransformErrorKind.Project:
                    return contentMapperTransformDiagnosticChain(file, label, ContentMapperProjectErrorDiagnostic(transformError));
                case TransformErrorKind.Request:
                    return contentMapperTransformDiagnosticChain(file, label, Diagnostics.The_content_mapper_process_failed_while_handling_the_transform_request);
                case TransformErrorKind.Response:
                    if (errorsAs<InvalidVirtualExtensionError>(transformError) is { } extensionError)
                    {
                        return contentMapperTransformDiagnosticChain(file, label, Diagnostics.The_content_mapper_returned_an_output_with_unsupported_virtual_extension_0, extensionError.Extension);
                    }
                    if (errorsAs<DiagnosticDirectiveError>(transformError) is { } directiveError)
                    {
                        Diagnostic detail = null;
                        switch (directiveError.Kind)
                        {
                            case DiagnosticDirectiveErrorKind.InvalidRange:
                                detail = AstUtil.NewCompilerDiagnostic(Diagnostics.Diagnostic_directive_0_returned_by_the_content_mapper_has_an_invalid_range, directiveError.Index);
                                break;
                            case DiagnosticDirectiveErrorKind.InvalidPolicy:
                                detail = AstUtil.NewCompilerDiagnostic(Diagnostics.The_content_mapper_returned_a_diagnostic_directive_with_invalid_policy_0, directiveError.Policy);
                                break;
                            case DiagnosticDirectiveErrorKind.ExpectMissingUnusedDiagnostic:
                                detail = AstUtil.NewCompilerDiagnostic(Diagnostics.Diagnostic_directive_0_returned_by_the_content_mapper_must_specify_unusedExpectDirectiveIndex_when_there_is_not_exactly_one_unusedExpectDirectiveDiagnostics_entry, directiveError.Index);
                                break;
                            case DiagnosticDirectiveErrorKind.InvalidUnusedDiagnosticIndex:
                                detail = AstUtil.NewCompilerDiagnostic(Diagnostics.Diagnostic_directive_0_returned_by_the_content_mapper_has_an_invalid_unusedExpectDirectiveIndex, directiveError.Index);
                                break;
                            case DiagnosticDirectiveErrorKind.Overlap:
                                detail = AstUtil.NewCompilerDiagnostic(Diagnostics.The_content_mapper_returned_diagnostic_directives_with_overlapping_virtual_ranges);
                                break;
                        }
                        if (detail != null)
                        {
                            if (directiveError.SupplementalIndex >= 0)
                            {
                                detail = AstUtil.NewDiagnosticChain(detail, Diagnostics.The_invalid_diagnostic_directive_is_in_supplemental_output_0_returned_by_the_content_mapper, directiveError.SupplementalIndex);
                            }
                            return contentMapperTransformDiagnosticWithDetail(file, label, detail);
                        }
                    }
                    return contentMapperTransformDiagnosticChain(file, label, Diagnostics.The_content_mapper_returned_an_invalid_transform_response);
                case TransformErrorKind.Mappings:
                    return AstUtil.NewDiagnostic(file, new TextRange(0, 0), Diagnostics.The_content_mapper_0_did_not_provide_the_required_position_mappings, label);
            }
        }
        return AstUtil.NewDiagnostic(file, new TextRange(0, 0), Diagnostics.The_content_mapper_0_failed_to_transform_this_file, label);
    }

    /// <summary>Go: <c>compiler.ContentMapperProjectErrorDiagnostic</c> — the localized diagnostic message for a project setup error.</summary>
    public static Message ContentMapperProjectErrorDiagnostic(Exception err)
    {
        if (errorsAs<ProjectError>(err) is { } projectError)
        {
            switch (projectError.Kind)
            {
                case ProjectErrorKind.MalformedResponse:
                    return Diagnostics.The_content_mapper_returned_a_project_response_that_could_not_be_decoded;
                case ProjectErrorKind.MissingConfigIdentity:
                    return Diagnostics.The_content_mapper_did_not_return_configIdentity_which_is_required_when_the_content_mapper_has_dynamicConfig_Colon_true_in_its_package_json;
                case ProjectErrorKind.NonAbsoluteWatchedFile:
                    return Diagnostics.The_content_mapper_returned_a_non_absolute_path_in_watchedFiles;
                case ProjectErrorKind.UnexpectedConfigIdentity:
                    return Diagnostics.The_content_mapper_returned_configIdentity_which_is_only_allowed_when_it_declares_dynamicConfig_Colon_true_in_its_package_json;
                case ProjectErrorKind.UnexpectedWatchedFiles:
                    return Diagnostics.The_content_mapper_returned_watchedFiles_which_is_only_allowed_when_it_declares_dynamicConfig_Colon_true_in_its_package_json;
            }
        }
        return Diagnostics.The_content_mapper_process_failed_while_handling_the_project_request;
    }

    /// <summary>Go: <c>compiler.contentMapperTransformDiagnosticChain</c>.</summary>
    internal static Diagnostic contentMapperTransformDiagnosticChain(SourceFile file, string label, Message message, params object[] args) =>
        contentMapperTransformDiagnosticWithDetail(file, label, AstUtil.NewCompilerDiagnostic(message, args));

    /// <summary>Go: <c>compiler.contentMapperTransformDiagnosticWithDetail</c>.</summary>
    internal static Diagnostic contentMapperTransformDiagnosticWithDetail(SourceFile file, string label, Diagnostic detail) =>
        AstUtil.NewDiagnostic(
            file,
            new TextRange(0, 0),
            Diagnostics.The_content_mapper_0_failed_to_transform_this_file,
            label).AddMessageChain(detail);

    /// <summary>
    /// Go: <c>compiler.contentMapperMappingDiagnostic</c> — the diagnostic reported against a mapper that produced an
    /// invalid span map, including the offsets involved so the mapper's author can locate the problem.
    /// </summary>
    internal static Diagnostic contentMapperMappingDiagnostic(SourceFile file, string label, TsSharp.SpanMapping.MappingError problem)
    {
        var loc = new TextRange(0, 0);
        switch (problem.Kind)
        {
            case TsSharp.SpanMapping.MappingErrorKind.Overlap:
                return AstUtil.NewDiagnostic(file, loc, Diagnostics.The_content_mapper_0_produced_overlapping_or_out_of_order_position_mappings_near_virtual_offset_1, label, problem.VirtualPos);
            case TsSharp.SpanMapping.MappingErrorKind.OutOfBounds:
                return AstUtil.NewDiagnostic(file, loc, Diagnostics.The_content_mapper_0_produced_a_position_mapping_that_points_outside_the_original_content_original_offset_1, label, problem.OriginalPos);
            case TsSharp.SpanMapping.MappingErrorKind.VerbatimMismatch:
                return AstUtil.NewDiagnostic(file, loc, Diagnostics.The_content_mapper_0_produced_a_verbatim_mapping_that_does_not_match_the_original_content_virtual_offset_1_original_offset_2, label, problem.VirtualPos, problem.OriginalPos);
            case TsSharp.SpanMapping.MappingErrorKind.Kind:
                return AstUtil.NewDiagnostic(file, loc, Diagnostics.The_content_mapper_0_produced_a_position_mapping_with_an_invalid_kind_near_virtual_offset_1, label, problem.VirtualPos);
            case TsSharp.SpanMapping.MappingErrorKind.Feature:
                return AstUtil.NewDiagnostic(file, loc, Diagnostics.The_content_mapper_0_produced_invalid_mapping_features_near_original_offset_1, label, problem.OriginalPos);
            default:
                return AstUtil.NewDiagnostic(file, loc, Diagnostics.The_content_mapper_0_did_not_provide_the_required_position_mappings, label);
        }
    }

    /// <summary>Go: <c>compiler.ContentMapperInitializationDiagnostic</c> — a fileless diagnostic for a mapper initialization failure.</summary>
    public static Diagnostic ContentMapperInitializationDiagnostic(string label, Exception err)
    {
        var initializeError = errorsAs<InitializeError>(err);
        if (initializeError != null && label == "")
        {
            label = initializeError.MapperName;
        }
        var diagnostic = AstUtil.NewCompilerDiagnostic(Diagnostics.The_content_mapper_0_could_not_be_initialized, label);
        if (initializeError != null)
        {
            switch (initializeError.Kind)
            {
                case InitializeErrorKind.ProcessStart:
                    return diagnostic.AddMessageChain(AstUtil.NewCompilerDiagnostic(Diagnostics.The_content_mapper_command_0_could_not_be_started_Colon_1, initializeError.Command, initializeError.Detail));
                case InitializeErrorKind.ProcessExit:
                    return diagnostic.AddMessageChain(AstUtil.NewCompilerDiagnostic(Diagnostics.The_content_mapper_process_exited_before_responding_to_the_initialize_request_exit_code_0, initializeError.ExitCode));
                case InitializeErrorKind.NoResponse:
                    return diagnostic.AddMessageChain(AstUtil.NewCompilerDiagnostic(Diagnostics.The_content_mapper_did_not_respond_to_the_initialize_request_within_0_seconds, initializeError.TimeoutSeconds));
                case InitializeErrorKind.InvalidResponse:
                    return diagnostic.AddMessageChain(AstUtil.NewCompilerDiagnostic(Diagnostics.The_content_mapper_returned_an_initialize_response_that_could_not_be_decoded_Colon_0, initializeError.Detail));
                case InitializeErrorKind.Request:
                    return diagnostic.AddMessageChain(AstUtil.NewCompilerDiagnostic(Diagnostics.The_content_mapper_s_initialize_request_failed_Colon_0, initializeError.Detail));
                case InitializeErrorKind.PositionEncoding:
                    return diagnostic.AddMessageChain(AstUtil.NewCompilerDiagnostic(Diagnostics.The_content_mapper_selected_unsupported_position_encoding_0, initializeError.PositionEncoding));
                case InitializeErrorKind.EmptyDiagnosticSource:
                    return diagnostic.AddMessageChain(AstUtil.NewCompilerDiagnostic(Diagnostics.The_content_mapper_diagnostic_source_must_not_be_empty));
                case InitializeErrorKind.ReservedDiagnosticSource:
                    return diagnostic.AddMessageChain(AstUtil.NewCompilerDiagnostic(Diagnostics.The_content_mapper_diagnostic_source_0_is_reserved_by_TypeScript, initializeError.DiagnosticSource));
            }
        }
        return diagnostic.AddMessageChain(AstUtil.NewCompilerDiagnostic(Diagnostics.The_content_mapper_process_could_not_be_started_or_initialized));
    }

    /// <summary>Go: <c>compiler.ContentMapperProjectDiagnostic</c> — a fileless diagnostic for project setup or mapper initialization.</summary>
    public static Diagnostic ContentMapperProjectDiagnostic(Exception err)
    {
        if (errorsAs<InitializeError>(err) != null)
        {
            return ContentMapperInitializationDiagnostic("", err);
        }
        return AstUtil.NewCompilerDiagnostic(ContentMapperProjectErrorDiagnostic(err));
    }

    /// <summary>Go: <c>errors.AsType[T](err)</c> — finds the first error in err's chain (inner exceptions) of type T.</summary>
    internal static T errorsAs<T>(Exception err) where T : Exception
    {
        for (var e = err; e != null; e = e.InnerException)
        {
            if (e is T t)
            {
                return t;
            }
        }
        return null;
    }

    /// <summary>Go: <c>slices.ContainsFunc(extensionGroups, path.ExtensionIsOneOf)</c>.</summary>
    internal static bool anyExtensionGroupMatches(string[][] extensionGroups, PathKey path)
    {
        foreach (var group in extensionGroups)
        {
            if (path.ExtensionIsOneOf(group))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Go: <c>core.Flatten</c>.</summary>
    internal static List<string> flatten(string[][] groups)
    {
        var result = new List<string>();
        foreach (var group in groups)
        {
            result.AddRange(group);
        }
        return result;
    }

    /// <summary>Go: <c>compiler.newSyntheticImport</c>.</summary>
    internal static Node newSyntheticImport(NodeFactory factory, string text, SourceFile file)
    {
        var moduleReference = factory.NewStringLiteral(text, TokenFlags.None);
        var importDecl = factory.NewImportDeclaration(null, null, moduleReference, null);
        moduleReference.Parent = importDecl;
        importDecl.Parent = file.AsNode();
        return moduleReference;
    }

    /// <summary>Go: <c>compiler.getLibraryNameFromLibFileName</c>.</summary>
    internal static string getLibraryNameFromLibFileName(string libFileName)
    {
        // Support resolving to lib.dom.d.ts -> @typescript/lib-dom, and
        //                      lib.dom.iterable.d.ts -> @typescript/lib-dom/iterable
        //                      lib.es2015.symbol.wellknown.d.ts -> @typescript/lib-es2015/symbol-wellknown
        var components = libFileName.Split('.');
        var path = new StringBuilder();
        path.Append("@typescript/lib-");
        if (components.Length > 1)
        {
            path.Append(components[1]);
        }
        int i = 2;
        while (i < components.Length && components[i] != "" && components[i] != "d")
        {
            if (i == 2)
            {
                path.Append('/');
            }
            else
            {
                path.Append('-');
            }
            path.Append(components[i]);
            i++;
        }
        return path.ToString();
    }

    /// <summary>Go: <c>compiler.getInferredLibraryNameResolveFrom</c>.</summary>
    internal static RootedFilePath getInferredLibraryNameResolveFrom(RootedDirectoryPath baseDirectory, string libFileName) =>
        baseDirectory.ResolveFile("__lib_node_modules_lookup_" + libFileName + "__.ts");

    /// <summary>Go: <c>compiler.getModeForTypeReferenceDirectiveInFile</c>.</summary>
    internal static ModuleKind getModeForTypeReferenceDirectiveInFile(FileReference @ref, SourceFile file, SourceFileMetaData meta, CompilerOptions options)
    {
        if (@ref.ResolutionMode != ResolutionMode.None)
        {
            return @ref.ResolutionMode;
        }
        return getDefaultResolutionModeForFile(getModuleFormatFileName(file), meta, options);
    }

    /// <summary>Go: <c>compiler.getModuleFormatFileName</c>.</summary>
    internal static RootedFilePath getModuleFormatFileName(HasFileName file)
    {
        if (file is SourceFile sourceFile)
        {
            var virtualFileName = sourceFile.VirtualFileName();
            if (!virtualFileName.IsEmpty)
            {
                return virtualFileName;
            }
        }
        return file.FileName();
    }

    /// <summary>Go: <c>compiler.getDefaultResolutionModeForFile</c>.</summary>
    internal static ModuleKind getDefaultResolutionModeForFile(RootedFilePath fileName, SourceFileMetaData meta, CompilerOptions options)
    {
        if (importSyntaxAffectsModuleResolution(options))
        {
            return AstUtil.GetImpliedNodeFormatForEmitWorker(fileName, options.GetEmitModuleKind(), meta);
        }
        return ResolutionMode.None;
    }

    /// <summary>Go: <c>compiler.getModeForUsageLocation</c>.</summary>
    internal static ModuleKind getModeForUsageLocation(RootedFilePath fileName, SourceFileMetaData meta, Node usage, CompilerOptions options)
    {
        if (AstUtil.IsImportDeclaration(usage.Parent) || usage.Parent.Kind == Kind.JSImportDeclaration || AstUtil.IsExportDeclaration(usage.Parent) || AstUtil.IsJSDocImportTag(usage.Parent))
        {
            bool isTypeOnly = AstUtil.IsExclusivelyTypeOnlyImportOrExport(usage.Parent);
            if (isTypeOnly)
            {
                ModuleKind @override = default;
                bool ok = false;
                switch (usage.Parent.Kind)
                {
                    case Kind.ImportDeclaration:
                    case Kind.JSImportDeclaration:
                        (@override, ok) = usage.Parent.AsImportDeclaration().Attributes.GetResolutionModeOverride(null);
                        break;
                    case Kind.ExportDeclaration:
                        (@override, ok) = usage.Parent.AsExportDeclaration().Attributes.GetResolutionModeOverride(null);
                        break;
                    case Kind.JSDocImportTag:
                        (@override, ok) = usage.Parent.AsJSDocImportTag().Attributes.GetResolutionModeOverride(null);
                        break;
                }
                if (ok)
                {
                    return @override;
                }
            }
        }
        if (AstUtil.IsLiteralTypeNode(usage.Parent) && AstUtil.IsImportTypeNode(usage.Parent.Parent))
        {
            var (@override, ok) = usage.Parent.Parent.AsImportTypeNode().Attributes.GetResolutionModeOverride(null);
            if (ok)
            {
                return @override;
            }
        }

        if (options != null && importSyntaxAffectsModuleResolution(options))
        {
            return getEmitSyntaxForUsageLocationWorker(fileName, meta, usage, options);
        }

        return ResolutionMode.None;
    }

    /// <summary>Go: <c>compiler.importSyntaxAffectsModuleResolution</c>.</summary>
    internal static bool importSyntaxAffectsModuleResolution(CompilerOptions options)
    {
        var moduleResolution = options.GetModuleResolutionKind();
        return ModuleResolutionKind.Node16 <= moduleResolution && moduleResolution <= ModuleResolutionKind.NodeNext ||
            options.GetResolvePackageJsonExports() || options.GetResolvePackageJsonImports();
    }

    /// <summary>Go: <c>compiler.getEmitSyntaxForUsageLocationWorker</c>.</summary>
    internal static ModuleKind getEmitSyntaxForUsageLocationWorker(RootedFilePath fileName, SourceFileMetaData meta, Node usage, CompilerOptions options)
    {
        if (AstUtil.IsRequireCall(usage.Parent, false /*requireStringLiteralLikeArgument*/) || AstUtil.IsExternalModuleReference(usage.Parent) && AstUtil.IsImportEqualsDeclaration(usage.Parent.Parent))
        {
            return ModuleKind.CommonJS;
        }
        var fileEmitMode = AstUtil.GetEmitModuleFormatOfFileWorker(fileName, options, meta);
        var call = AstUtil.WalkUpParenthesizedExpressions(usage.Parent);
        if (AstUtil.IsImportCall(call))
        {
            if (AstUtil.IsSourcePhaseImportCall(call))
            {
                return ModuleKind.ESNext;
            }
            if (AstUtil.ShouldTransformImportCall(fileName, options, fileEmitMode))
            {
                return ModuleKind.CommonJS;
            }
            return ModuleKind.ESNext;
        }
        // If we're in --module preserve on an input file, we know that an import
        // is an import. But if this is a declaration file, we'd prefer to use the
        // impliedNodeFormat. Since we want things to be consistent between the two,
        // we need to issue errors when the user writes ESM syntax in a definitely-CJS
        // file, until/unless declaration emit can indicate a true ESM import. On the
        // other hand, writing CJS syntax in a definitely-ESM file is fine, since declaration
        // emit preserves the CJS syntax.
        if (fileEmitMode == ModuleKind.CommonJS)
        {
            return ModuleKind.CommonJS;
        }
        if (fileEmitMode.IsNonNodeESM() || fileEmitMode == ModuleKind.Preserve)
        {
            return ModuleKind.ESNext;
        }
        return ModuleKind.None;
    }
}
