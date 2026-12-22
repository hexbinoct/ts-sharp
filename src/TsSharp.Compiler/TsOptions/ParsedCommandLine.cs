// Ported from TypeScript v7.1.2: tsc/internal/tsoptions/parsedcommandline.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.Globbing;
using TsSharp.OutputPathing;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsMatch;
using Diagnostic = TsSharp.Ast.Diagnostic;

namespace TsSharp.TsOptions;

/// <summary>Go: <c>type SourceOutputAndProjectReference struct</c>.</summary>
public sealed class SourceOutputAndProjectReference
{
    public RootedFilePath Source;
    public PathKey SourcePath;
    public RootedFilePath OutputDts;
    public PathKey OutputDtsPath;
    public ParsedCommandLine? Resolved;
}

/// <summary>
/// Go: <c>type ParsedCommandLine struct</c> — the result of parsing a command line or a tsconfig.json. Go's
/// <c>sync.Once</c>-guarded caches are <see cref="LazyInitializer"/>-guarded here.
/// Go also asserts it implements <c>module.ResolvedProjectReference</c>; that interface belongs to the module lane.
/// </summary>
public sealed class ParsedCommandLine : OutputPathsHost, TsSharp.Module.IResolvedProjectReference
{
    private const string FileGlobPattern = "*.{js,jsx,mjs,cjs,ts,tsx,mts,cts,json}";
    private const string RecursiveFileGlobPattern = "**/*.{js,jsx,mjs,cjs,ts,tsx,mts,cts,json}";

    public ParsedOptions ParsedConfig = new(); // json:"parsedConfig"

    public TsConfigSourceFile? ConfigFile; // json:"configFile" — used in Program and ExecuteCommandLine
    public List<Diagnostic> Errors = []; // json:"errors"
    public object? Raw; // json:"raw"
    public bool? CompileOnSave; // json:"compileOnSave"

    internal ConfigFileSpecs? ConfigFileSpecsField;
    internal RootedDirectoryPath BaseDirectoryField;
    internal CaseSensitivity CaseSensitivityField;

    private bool _wildcardDirectoriesDone;
    private object? _wildcardDirectoriesLock;
    internal Dictionary<RootedDirectoryPath, bool>? WildcardDirectoriesField;

    private bool _includeGlobsDone;
    private object? _includeGlobsLock;
    internal Glob[]? IncludeGlobs;

    private bool _sourceAndOutputMapsDone;
    private object? _sourceAndOutputMapsLock;
    private Dictionary<PathKey, SourceOutputAndProjectReference>? _sourceToProjectReference;
    private Dictionary<PathKey, SourceOutputAndProjectReference>? _outputDtsToProjectReference;

    private bool _commonSourceDirectoryDone;
    private object? _commonSourceDirectoryLock;
    private RootedDirectoryPath _commonSourceDirectory;

    private bool _resolvedProjectReferencePathsDone;
    private object? _resolvedProjectReferencePathsLock;
    private RootedFilePath[]? _resolvedProjectReferencePaths;

    internal int LiteralFileNamesLen;
    internal string[]? RootFileNamesForDiagnostics;

    private bool _filePathsDone;
    private object? _filePathsLock;
    private Set<PathKey>? _filePaths;

    private bool _contentMapperExtensionRewritesDone;
    private object? _contentMapperExtensionRewritesLock;
    private ExtensionRewrite[]? _contentMapperExtensionRewrites;

    private bool _contentMapperFileMatcherDone;
    private object? _contentMapperFileMatcherLock;
    private FileMatcher? _contentMapperFileMatcher;

    private bool _localeDone;
    private object? _localeLock;
    private TsSharp.Localization.Locale _locale;

    /// <summary>
    /// Go: <c>fileGlobPatterns</c> — the include file glob patterns for this command line, augmenting the built-in
    /// patterns with the extensions registered by its content mappers so that created content-mapped files are
    /// recognized as possible root files.
    /// </summary>
    private (string fileGlob, string recursiveFileGlob) FileGlobPatterns()
    {
        string[] mapperExtensions = ContentMapperExtensions();
        if (mapperExtensions.Length == 0)
        {
            return (FileGlobPattern, RecursiveFileGlobPattern);
        }
        var extensions = new List<string>(9 + mapperExtensions.Length) { "js", "jsx", "mjs", "cjs", "ts", "tsx", "mts", "cts", "json" };
        foreach (string extension in mapperExtensions)
        {
            extensions.Add(extension.StartsWith('.') ? extension[1..] : extension);
        }
        string fileGlob = "*.{" + string.Join(",", extensions) + "}";
        return (fileGlob, "**/" + fileGlob);
    }

    /// <summary>Go: <c>(*ParsedCommandLine).WithFileNames</c>.</summary>
    public ParsedCommandLine WithFileNames(RootedFilePath[]? fileNames)
    {
        ParsedOptions parsedConfig = ParsedConfig.ShallowCopy();
        parsedConfig.FileNames = fileNames;
        return CopyWith(parsedConfig, LiteralFileNamesLen);
    }

    private ParsedCommandLine CopyWith(ParsedOptions parsedConfig, int literalFileNamesLen) => new()
    {
        ParsedConfig = parsedConfig,
        ConfigFile = ConfigFile,
        Errors = Errors,
        Raw = Raw,
        CompileOnSave = CompileOnSave,
        ConfigFileSpecsField = ConfigFileSpecsField,
        BaseDirectoryField = BaseDirectoryField,
        CaseSensitivityField = CaseSensitivityField,
        WildcardDirectoriesField = WildcardDirectoriesField,
        IncludeGlobs = IncludeGlobs,
        LiteralFileNamesLen = literalFileNamesLen,
        RootFileNamesForDiagnostics = RootFileNamesForDiagnostics,
    };

    internal ConfigFileSpecs? GetConfigFileSpecs()
    {
        if (ConfigFileSpecsField is not null)
        {
            return ConfigFileSpecsField;
        }
        return ConfigFile?.ConfigFileSpecs;
    }

    /// <summary>Go: <c>(*ParsedCommandLine).ConfigName</c> (nil-safe static form).</summary>
    public static RootedFilePath ConfigNameOf(ParsedCommandLine? p)
    {
        if (p?.ConfigFile is null)
        {
            return default;
        }
        return p.ConfigFile.SourceFile.FileName();
    }

    /// <summary>Go: <c>(*ParsedCommandLine).ConfigName</c>.</summary>
    public RootedFilePath ConfigName() => ConfigNameOf(this);

    /// <summary>Go: <c>(*ParsedCommandLine).ConfigFileName</c>.</summary>
    public RootedFilePath ConfigFileName()
    {
        RootedFilePath configName = ConfigName();
        if (!configName.IsEmpty)
        {
            return configName;
        }
        return CompilerOptions()!.ConfigFilePath;
    }

    public Dictionary<PathKey, SourceOutputAndProjectReference>? SourceToProjectReference() => _sourceToProjectReference;

    public Dictionary<PathKey, SourceOutputAndProjectReference>? OutputDtsToProjectReference() => _outputDtsToProjectReference;

    /// <summary>Go: <c>(*ParsedCommandLine).ParseInputOutputNames</c>.</summary>
    public void ParseInputOutputNames()
    {
        if (Volatile.Read(ref _sourceAndOutputMapsDone))
        {
            return; // PERF: skip allocating the initializer delegate once done.
        }
        LazyInitializer.EnsureInitialized(ref _sourceToProjectReference, ref _sourceAndOutputMapsDone, ref _sourceAndOutputMapsLock, () =>
        {
            var sourceToOutput = new Dictionary<PathKey, SourceOutputAndProjectReference>();
            var outputDtsToSource = new Dictionary<PathKey, SourceOutputAndProjectReference>();

            foreach ((RootedFilePath outputDtsFileName, RootedFilePath sourceFileName) in GetOutputDeclarationAndSourceFileNames())
            {
                var projectReference = new SourceOutputAndProjectReference
                {
                    Source = sourceFileName,
                    SourcePath = CaseSensitivityField.PathKey(sourceFileName.AsPath()),
                    OutputDts = outputDtsFileName,
                    Resolved = this,
                };
                if (!outputDtsFileName.IsEmpty)
                {
                    projectReference.OutputDtsPath = CaseSensitivityField.PathKey(outputDtsFileName.AsPath());
                    outputDtsToSource[projectReference.OutputDtsPath] = projectReference;
                }
                sourceToOutput[projectReference.SourcePath] = projectReference;
            }
            _outputDtsToProjectReference = outputDtsToSource;
            return sourceToOutput;
        });
    }

    /// <summary>Go: <c>(*ParsedCommandLine).CommonSourceDirectory</c>.</summary>
    public RootedDirectoryPath CommonSourceDirectory()
    {
        // PERF: the method-group/lambda argument below allocates a delegate per call; skip it once initialized
        // (Go's sync.Once fast path does not allocate).
        if (Volatile.Read(ref _commonSourceDirectoryDone))
        {
            return _commonSourceDirectory;
        }
        return LazyInitializer.EnsureInitialized(ref _commonSourceDirectory, ref _commonSourceDirectoryDone, ref _commonSourceDirectoryLock, () =>
        {
            RootedFilePath[]? Files() => CoreUtil.Filter(ParsedConfig.FileNames, (RootedFilePath file) =>
                !(ParsedConfig.CompilerOptions!.NoEmitForJsFiles.IsTrue() && file.HasJSFileExtension()) && !file.IsDeclarationFile());

            return OutputPathsUtil.GetCommonSourceDirectory(
                ParsedConfig.CompilerOptions!,
                Files,
                BaseDirectory(),
                CaseSensitivity(),
                null);
        });
    }

    /// <summary>Go: <c>(*ParsedCommandLine).BaseDirectory</c>.</summary>
    public RootedDirectoryPath BaseDirectory() => BaseDirectoryField;

    /// <summary>Go: <c>(*ParsedCommandLine).CaseSensitivity</c>.</summary>
    public CaseSensitivity CaseSensitivity() => CaseSensitivityField;

    private IEnumerable<(RootedFilePath dtsName, RootedFilePath inputName)> GetOutputDeclarationAndSourceFileNames()
    {
        foreach (RootedFilePath fileName in ParsedConfig.FileNames ?? [])
        {
            RootedFilePath outputDts = default;
            if (!fileName.IsDeclarationFile() && !fileName.ExtensionIs(TsPathUtil.ExtensionJson))
            {
                outputDts = OutputPathsUtil.GetOutputDeclarationFileNameWorker(fileName, CompilerOptions()!, this);
            }
            yield return (outputDts, fileName);
        }
    }

    /// <summary>Go: <c>(*ParsedCommandLine).GetOutputFileNames</c>.</summary>
    public IEnumerable<RootedFilePath> GetOutputFileNames()
    {
        foreach (RootedFilePath fileName in ParsedConfig.FileNames ?? [])
        {
            if (fileName.IsDeclarationFile())
            {
                continue;
            }
            RootedFilePath jsFileName = OutputPathsUtil.GetOutputJSFileName(fileName, CompilerOptions()!, this);
            bool isJson = fileName.ExtensionIs(TsPathUtil.ExtensionJson);
            if (!jsFileName.IsEmpty)
            {
                yield return jsFileName;
                if (!isJson)
                {
                    RootedFilePath sourceMap = OutputPathsUtil.GetSourceMapFilePath(jsFileName, CompilerOptions()!);
                    if (!sourceMap.IsEmpty)
                    {
                        yield return sourceMap;
                    }
                }
            }
            if (isJson)
            {
                continue;
            }
            if (CompilerOptions()!.GetEmitDeclarations())
            {
                RootedFilePath dtsFileName = OutputPathsUtil.GetOutputDeclarationFileNameWorker(fileName, CompilerOptions()!, this);
                yield return dtsFileName;
                if (GetContentMapperForFileName(fileName) is null && CompilerOptions()!.GetAreDeclarationMapsEnabled())
                {
                    yield return dtsFileName.AppendSuffix(".map");
                }
            }
        }
    }

    /// <summary>Go: <c>(*ParsedCommandLine).GetBuildInfoFileName</c>.</summary>
    public RootedFilePath GetBuildInfoFileName() => OutputPathsUtil.GetBuildInfoFileName(CompilerOptions()!, CaseSensitivityField);

    /// <summary>Go: <c>(*ParsedCommandLine).WildcardDirectories</c> — the cached wildcard directories (nil-safe static form).</summary>
    public static Dictionary<RootedDirectoryPath, bool>? WildcardDirectoriesOf(ParsedCommandLine? p) => p?.WildcardDirectories();

    /// <summary>Go: <c>(*ParsedCommandLine).WildcardDirectories</c>.</summary>
    public Dictionary<RootedDirectoryPath, bool>? WildcardDirectories()
    {
        lock (LazyInitializer.EnsureInitialized(ref _wildcardDirectoriesLock))
        {
            if (!_wildcardDirectoriesDone)
            {
                if (WildcardDirectoriesField is null)
                {
                    ConfigFileSpecs specs = GetConfigFileSpecs()!;
                    WildcardDirectoriesField = TsOptionsUtil.GetWildcardDirectories(
                        specs.ValidatedIncludeSpecs,
                        specs.ValidatedExcludeSpecs,
                        BaseDirectoryField,
                        CaseSensitivityField);
                }
                _wildcardDirectoriesDone = true;
            }
            return WildcardDirectoriesField;
        }
    }

    /// <summary>Go: <c>(*ParsedCommandLine).WildcardDirectoryGlobs</c>.</summary>
    public Glob[]? WildcardDirectoryGlobs()
    {
        Dictionary<RootedDirectoryPath, bool>? wildcardDirectories = WildcardDirectories();
        if (wildcardDirectories is null)
        {
            return null;
        }

        lock (LazyInitializer.EnsureInitialized(ref _includeGlobsLock))
        {
            if (!_includeGlobsDone)
            {
                if (IncludeGlobs is null)
                {
                    (string fileGlob, string recursiveFileGlob) = FileGlobPatterns();
                    var globs = new List<Glob>(wildcardDirectories.Count);
                    // Go iterates the map in random order; the glob list is only used for "any match" checks.
                    foreach (KeyValuePair<RootedDirectoryPath, bool> entry in wildcardDirectories)
                    {
                        string pattern = TsPathUtil.CombinePaths(entry.Key.AsString(), entry.Value ? recursiveFileGlob : fileGlob);
                        (Glob? parsed, Exception? err) = GlobUtil.Parse(pattern);
                        if (err is null && parsed is not null)
                        {
                            globs.Add(parsed);
                        }
                    }
                    IncludeGlobs = globs.ToArray();
                }
                _includeGlobsDone = true;
            }
            return IncludeGlobs;
        }
    }

    /// <summary>Go: <c>(*ParsedCommandLine).LiteralFileNames</c> — normalized file names explicitly specified in `files`.</summary>
    public RootedFilePath[]? LiteralFileNames()
    {
        if (ConfigFile is not null)
        {
            return FileNames().AsSpan(0, LiteralFileNamesLen).ToArray();
        }
        return null;
    }

    public void SetParsedOptions(ParsedOptions o) => ParsedConfig = o;

    public void SetCompilerOptions(CompilerOptions o) => ParsedConfig.CompilerOptions = o;

    /// <summary>Go: <c>(*ParsedCommandLine).CompilerOptions</c> (nil-safe static form).</summary>
    public static CompilerOptions? CompilerOptionsOf(ParsedCommandLine? p) => p?.ParsedConfig.CompilerOptions;

    /// <summary>Go: <c>(*ParsedCommandLine).CompilerOptions</c>.</summary>
    public CompilerOptions? CompilerOptions() => ParsedConfig.CompilerOptions;

    public void SetTypeAcquisition(TypeAcquisition o) => ParsedConfig.TypeAcquisition = o;

    public TypeAcquisition? TypeAcquisition() => ParsedConfig.TypeAcquisition;

    /// <summary>Go: <c>(*ParsedCommandLine).FileNames</c> — all file names matched by files, include, and exclude patterns.</summary>
    public RootedFilePath[] FileNames() => ParsedConfig.FileNames ?? [];

    /// <summary>Go: <c>(*ParsedCommandLine).RootFileNameForDiagnostic</c>.</summary>
    public string RootFileNameForDiagnostic(int index)
    {
        if (RootFileNamesForDiagnostics is not null && index < RootFileNamesForDiagnostics.Length)
        {
            return RootFileNamesForDiagnostics[index];
        }
        return ParsedConfig.FileNames![index].AsString();
    }

    /// <summary>Go: <c>(*ParsedCommandLine).FilePaths</c>.</summary>
    public Set<PathKey> FilePaths()
    {
        // PERF: the method-group/lambda argument below allocates a delegate per call; skip it once initialized
        // (Go's sync.Once fast path does not allocate).
        if (Volatile.Read(ref _filePathsDone))
        {
            return _filePaths!;
        }
        return LazyInitializer.EnsureInitialized(ref _filePaths, ref _filePathsDone, ref _filePathsLock, () =>
        {
            RootedFilePath[] fileNames = FileNames();
            var filePaths = CollectionsUtil.NewSetWithSizeHint<PathKey>(fileNames.Length);
            foreach (RootedFilePath fileName in fileNames)
            {
                filePaths.Add(CaseSensitivityField.PathKey(fileName.AsPath()));
            }
            return filePaths;
        })!;
    }

    public ProjectReference[]? ProjectReferences() => ParsedConfig.ProjectReferences;

    /// <summary>Go: <c>(*ParsedCommandLine).ContentMappers</c>.</summary>
    public Mapper[]? ContentMappers() => ParsedConfig.ContentMappers;

    /// <summary>
    /// Go: <c>(*ParsedCommandLine).ContentMapperExtensions</c> — the flattened list of file extensions registered by
    /// the config's content mappers.
    /// </summary>
    public string[] ContentMapperExtensions()
    {
        List<string>? extensions = CoreUtil.FlatMap<Mapper, string>(ContentMappers(), static (Mapper m) => m.Definition.Extensions);
        return CoreUtil.Deduplicate(extensions?.ToArray()) ?? [];
    }

    /// <summary>Go: <c>(*ParsedCommandLine).ContentMapperExtensionRewrites</c>.</summary>
    public ExtensionRewrite[]? ContentMapperExtensionRewrites()
    {
        // PERF: the method-group/lambda argument below allocates a delegate per call; skip it once initialized
        // (Go's sync.Once fast path does not allocate).
        if (Volatile.Read(ref _contentMapperExtensionRewritesDone))
        {
            return _contentMapperExtensionRewrites;
        }
        return LazyInitializer.EnsureInitialized(ref _contentMapperExtensionRewrites, ref _contentMapperExtensionRewritesDone,
            ref _contentMapperExtensionRewritesLock, ComputeContentMapperExtensionRewrites);
    }

    private ExtensionRewrite[]? ComputeContentMapperExtensionRewrites()
    {
        List<ExtensionRewrite>? result = null;
        bool hasNonIdentityMapping = false;
        bool ignoreCase = CaseSensitivity().IsCaseInsensitive();
        foreach (Mapper mapper in ContentMappers() ?? [])
        {
            Dictionary<string, string>? outputExtensions = mapper.Definition.OutputExtensions;
            foreach (string source in mapper.Definition.Extensions ?? [])
            {
                (string target, bool ok) = TsOptionsUtil.GetContentMapperOutputExtension(outputExtensions, source, ignoreCase);
                if (!ok || target == source || ignoreCase && StringUtil.EqualFold(target, source))
                {
                    target = source;
                }
                else
                {
                    hasNonIdentityMapping = true;
                }
                (result ??= []).Add(new ExtensionRewrite(source, target, mapper.Include is null));
            }
        }
        if (!hasNonIdentityMapping)
        {
            return null;
        }
        // Identity entries prevent shorter mappings from claiming a longer registered extension.
        // The runtime helper uses the first match, so emit the longest extensions first.
        GoSort.SortStableFunc(result!, static (a, b) => b.Source.Length - a.Source.Length);
        return result!.ToArray();
    }

    /// <summary>
    /// Go: <c>(*ParsedCommandLine).GetContentMapperForFileName</c> — selects a mapper without executing it. Explicit
    /// include filters take precedence over extension-only registrations; otherwise preserve longest-extension matching.
    /// </summary>
    public Mapper? GetContentMapperForFileName(RootedFilePath fileName) => ContentMapperFileMatcher().GetMapperForFileName(fileName);

    /// <summary>Go: <c>(*ParsedCommandLine).ContentMapperFileMatcher</c>.</summary>
    public FileMatcher ContentMapperFileMatcher()
    {
        // PERF: the method-group/lambda argument below allocates a delegate per call; skip it once initialized
        // (Go's sync.Once fast path does not allocate).
        if (Volatile.Read(ref _contentMapperFileMatcherDone))
        {
            return _contentMapperFileMatcher!;
        }
        return LazyInitializer.EnsureInitialized(ref _contentMapperFileMatcher, ref _contentMapperFileMatcherDone, ref _contentMapperFileMatcherLock,
            () => ContentMapperUtil.NewFileMatcher(ContentMappers(), BaseDirectoryField, CaseSensitivity()))!;
    }

    public string ContentMapperExtensionForFileName(RootedFilePath fileName) => ContentMapperFileMatcher().ExtensionForFileName(fileName);

    /// <summary>Go: <c>(*ParsedCommandLine).ResolvedProjectReferencePaths</c>.</summary>
    public RootedFilePath[]? ResolvedProjectReferencePaths()
    {
        // PERF: the method-group/lambda argument below allocates a delegate per call; skip it once initialized
        // (Go's sync.Once fast path does not allocate).
        if (Volatile.Read(ref _resolvedProjectReferencePathsDone))
        {
            return _resolvedProjectReferencePaths;
        }
        return LazyInitializer.EnsureInitialized(ref _resolvedProjectReferencePaths, ref _resolvedProjectReferencePathsDone,
            ref _resolvedProjectReferencePathsLock, () => CoreUtil.Map(ParsedConfig.ProjectReferences, CoreUtil.ResolveProjectReferencePath));
    }

    /// <summary>Go: <c>(*ParsedCommandLine).ExtendedSourceFiles</c>.</summary>
    public RootedFilePath[]? ExtendedSourceFiles() => ConfigFile?.ExtendedSourceFiles?.ToArray();

    /// <summary>Go: <c>(*ParsedCommandLine).GetConfigFileParsingDiagnostics</c>.</summary>
    public Diagnostic[] GetConfigFileParsingDiagnostics()
    {
        if (ConfigFile is not null)
        {
            // todo: !!! should be ConfigFile.ParseDiagnostics, check if they are the same
            Diagnostic[] parse = ConfigFile.SourceFile.Diagnostics() ?? [];
            var result = new Diagnostic[parse.Length + Errors.Count];
            parse.CopyTo(result, 0);
            Errors.CopyTo(result, parse.Length);
            return result;
        }
        return Errors.ToArray();
    }

    /// <summary>
    /// Go: <c>(*ParsedCommandLine).PossiblyMatchesFileName</c> — a fast check to see if a file is currently included by
    /// a config or would be included if the file were to be created. It may return false positives.
    /// </summary>
    public bool PossiblyMatchesFileName(RootedFilePath fileName)
    {
        PathKey path = CaseSensitivityField.PathKey(fileName.AsPath());
        if (FilePaths().Has(path))
        {
            return true;
        }

        ConfigFileSpecs specs = GetConfigFileSpecs()!;
        foreach (PathPattern include in specs.ValidatedIncludeSpecs ?? [])
        {
            string text = include.AsString();
            if (text.AsSpan().IndexOfAny('*', '?') < 0 && !VfsMatchUtil.IsImplicitGlob(text))
            {
                PathKey includePath = CaseSensitivity().PathKey(TsPathUtil.ToRootedPath(text, BaseDirectory()));
                if (includePath == path)
                {
                    return true;
                }
            }
        }
        if (GetContentMapperForFileName(fileName) is not null)
        {
            PathKey directoryPath = path.Parent();
            if (PossiblyMatchesDirectoryName(directoryPath))
            {
                return true;
            }
        }
        Glob[]? wildcardDirectoryGlobs = WildcardDirectoryGlobs();
        if (wildcardDirectoryGlobs is not null && wildcardDirectoryGlobs.Length > 0)
        {
            foreach (Glob glob in wildcardDirectoryGlobs)
            {
                if (glob.Match(fileName.AsString()))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>Go: <c>(*ParsedCommandLine).PossiblyMatchesDirectoryName</c>.</summary>
    public bool PossiblyMatchesDirectoryName(PathKey directoryPath)
    {
        Dictionary<RootedDirectoryPath, bool>? wildcardDirectories = WildcardDirectories();
        if (wildcardDirectories is null)
        {
            return false;
        }
        foreach (KeyValuePair<RootedDirectoryPath, bool> entry in wildcardDirectories)
        {
            PathKey wildcardDirPath = CaseSensitivityField.PathKey(entry.Key.AsPath());
            if (entry.Value)
            {
                if (wildcardDirPath.ContainsPath(directoryPath))
                {
                    return true;
                }
            }
            else if (wildcardDirPath == directoryPath)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Go: <c>(*ParsedCommandLine).IsExcludedDirectory</c>.</summary>
    public bool IsExcludedDirectory(RootedDirectoryPath directoryPath)
    {
        ConfigFileSpecs? specs = GetConfigFileSpecs();
        if (specs is null)
        {
            return false;
        }
        // Match excluded directories themselves, not just the files beneath them.
        PathPattern[]? directorySpecs = CoreUtil.Map(specs.ValidatedExcludeSpecs, static (PathPattern spec) =>
        {
            string text = spec.AsString();
            if (text.EndsWith("/*", StringComparison.Ordinal))
            {
                text = text[..^2] + "/**";
            }
            else if (VfsMatchUtil.IsImplicitGlob(TsPathUtil.GetBaseFileName(text)))
            {
                text = TsPathUtil.CombinePaths(text, "**");
            }
            return TsPathUtil.ToPathPattern(text);
        });
        SpecMatcher? matcher = VfsMatchUtil.NewSpecMatcher(directorySpecs, BaseDirectory(), Usage.UsageExclude, CaseSensitivity());
        return matcher is not null && matcher.MatchString(directoryPath.AsString());
    }

    /// <summary>Go: <c>(*ParsedCommandLine).GetMatchedFileSpec</c>.</summary>
    public string GetMatchedFileSpec(RootedFilePath fileName) =>
        GetConfigFileSpecs()!.GetMatchedFileSpec(CaseSensitivityField.PathKey(fileName.AsPath())).AsString();

    /// <summary>Go: <c>(*ParsedCommandLine).GetMatchedIncludeSpec</c>.</summary>
    public (string spec, bool isDefault) GetMatchedIncludeSpec(RootedFilePath fileName)
    {
        ConfigFileSpecs specs = GetConfigFileSpecs()!;
        if (specs.ValidatedIncludeSpecs is null || specs.ValidatedIncludeSpecs.Length == 0)
        {
            return ("", false);
        }

        if (specs.IsDefaultIncludeSpec)
        {
            return (specs.ValidatedIncludeSpecs[0].AsString(), true);
        }

        return (specs.GetMatchedIncludeSpec(fileName, BaseDirectoryField, CaseSensitivityField).AsString(), false);
    }

    /// <summary>Go: <c>(*ParsedCommandLine).ReloadFileNamesOfParsedCommandLine</c>.</summary>
    public ParsedCommandLine ReloadFileNamesOfParsedCommandLine(IFS fs)
    {
        ParsedOptions parsedConfig = ParsedConfig.ShallowCopy();
        (RootedFilePath[] fileNames, int literalFileNamesLen) = TsOptionsUtil.GetFileNamesFromConfigSpecs(
            GetConfigFileSpecs()!,
            BaseDirectory(),
            CompilerOptions()!,
            fs,
            ContentMapperExtensions(),
            ContentMapperFileMatcher());
        parsedConfig.FileNames = fileNames;
        return CopyWith(parsedConfig, literalFileNamesLen);
    }

    /// <summary>Go: <c>(*ParsedCommandLine).Locale</c>.</summary>
    public TsSharp.Localization.Locale Locale()
    {
        lock (LazyInitializer.EnsureInitialized(ref _localeLock))
        {
            if (!_localeDone)
            {
                (_locale, _) = TsSharp.Localization.LocaleUtil.Parse(CompilerOptions()!.Locale);
                _localeDone = true;
            }
            return _locale;
        }
    }
}

public static partial class TsOptionsUtil
{
    /// <summary>Go: <c>NewParsedCommandLine</c>.</summary>
    public static ParsedCommandLine NewParsedCommandLine(
        CompilerOptions compilerOptions,
        RootedFilePath[]? rootFileNames,
        ProjectReference[]? projectReferences,
        RootedDirectoryPath baseDirectory,
        CaseSensitivity caseSensitivity) => new()
        {
            ParsedConfig = new ParsedOptions
            {
                CompilerOptions = compilerOptions,
                FileNames = rootFileNames,
                ProjectReferences = projectReferences,
            },
            BaseDirectoryField = baseDirectory,
            CaseSensitivityField = caseSensitivity,
        };

    internal static (string output, bool ok) GetContentMapperOutputExtension(Dictionary<string, string>? outputExtensions, string sourceExtension, bool ignoreCase)
    {
        if (outputExtensions is not null && outputExtensions.TryGetValue(sourceExtension, out string? output))
        {
            return (output, true);
        }
        if (ignoreCase && outputExtensions is not null)
        {
            // Go iterates the map in random order; at most one key can equal sourceExtension case-insensitively in
            // practice (duplicates are rejected during config validation).
            foreach (KeyValuePair<string, string> entry in outputExtensions)
            {
                if (StringUtil.EqualFold(entry.Key, sourceExtension))
                {
                    return (entry.Value, true);
                }
            }
        }
        return ("", false);
    }
}
