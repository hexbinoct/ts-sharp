// Ported from TypeScript v7.1.2: tsc/internal/compiler/projectreferencefilemapper.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.TsOptions;
using TsSharp.TsPath;

namespace TsSharp.Compiling;

/// <summary>Go: the callback of <c>rangeResolvedProjectReference</c>.</summary>
public delegate bool ResolvedProjectReferenceCallback(PathKey path, ParsedCommandLine config, ParsedCommandLine parent, int index);

/// <summary>Go: <c>compiler.projectReferenceFileMapper</c>.</summary>
internal sealed class projectReferenceFileMapper
{
    internal ParsedCommandLine config;
    internal bool useSourceOfProjectReference;
    internal readonly Set<PathKey> dtsDirectories = new();

    internal Dictionary<PathKey, ParsedCommandLine> configToProjectReference; // All the resolved references needed
    internal Dictionary<PathKey, List<PathKey>> referencesInConfigFile; // Map of config file to its references
    internal Dictionary<PathKey, SourceOutputAndProjectReference> sourceToProjectReference;
    internal Dictionary<PathKey, SourceOutputAndProjectReference> outputDtsToProjectReference;

    // Store all the realpath from dts in node_modules to source file from project reference needed during parsing so it can be used later
    internal readonly SyncMap<PathKey, SourceOutputAndProjectReference> realpathDtsToSource = new();

    /// <summary>Go: <c>(*projectReferenceFileMapper).resolutionHost</c>.</summary>
    internal IResolutionHost resolutionHost(IResolutionHost host)
    {
        if (useSourceOfProjectReference && outputDtsToProjectReference is { Count: > 0 })
        {
            return CompilerUtil.newProjectReferenceDtsFakingHost(host, this);
        }
        return host;
    }

    /// <summary>Go: <c>(*projectReferenceFileMapper).rootConfigPath</c>.</summary>
    internal PathKey rootConfigPath()
    {
        if (config.ConfigFile == null)
        {
            return default;
        }
        return config.ConfigFile.SourceFile.PathKey();
    }

    /// <summary>Go: <c>(*projectReferenceFileMapper).getParseFileRedirect</c>.</summary>
    internal (RootedFilePath fileName, PathKey path) getParseFileRedirect(HasFileName file)
    {
        if (useSourceOfProjectReference)
        {
            // Map to source file from project reference
            var source = getProjectReferenceFromOutputDts(file.PathKey());
            if (source == null)
            {
                (source, _) = realpathDtsToSource.Load(file.PathKey());
            }
            if (source != null)
            {
                return (source.Source, source.SourcePath);
            }
        }
        else
        {
            // Map to dts file from project reference
            var output = getProjectReferenceFromSource(file.PathKey());
            if (output != null && !output.OutputDts.IsEmpty)
            {
                return (output.OutputDts, output.OutputDtsPath);
            }
        }
        return (default, default);
    }

    /// <summary>Go: <c>(*projectReferenceFileMapper).getResolvedProjectReferences</c>.</summary>
    internal ParsedCommandLine[] getResolvedProjectReferences()
    {
        if (referencesInConfigFile != null && referencesInConfigFile.TryGetValue(rootConfigPath(), out var refs))
        {
            var result = new List<ParsedCommandLine>(refs?.Count ?? 0);
            foreach (var refPath in refs ?? [])
            {
                configToProjectReference.TryGetValue(refPath, out var refConfig);
                result.Add(refConfig);
            }
            return result.ToArray();
        }
        return null;
    }

    /// <summary>Go: <c>(*projectReferenceFileMapper).getProjectReferenceFromSource</c>.</summary>
    internal SourceOutputAndProjectReference getProjectReferenceFromSource(PathKey path) =>
        sourceToProjectReference != null && sourceToProjectReference.TryGetValue(path, out var value) ? value : null;

    /// <summary>
    /// Go: <c>(*projectReferenceFileMapper).contentMappedSources</c> — referenced projects' content-mapped sources and
    /// extensions. These sources must resolve whether the program loads them directly or redirects to outputs.
    /// </summary>
    internal (Set<PathKey> sources, string[] extensions) contentMappedSources()
    {
        Set<PathKey> sources = null;
        List<string> extensions = null;
        rangeResolvedProjectReference((_, config, _, _) =>
        {
            if (config == null)
            {
                return true;
            }
            var configExtensions = config.ContentMapperExtensions();
            if (configExtensions is not { Length: > 0 })
            {
                return true;
            }
            (extensions ??= []).AddRange(configExtensions);
            foreach (var (path, @ref) in config.SourceToProjectReference() ?? [])
            {
                if (config.GetContentMapperForFileName(@ref.Source) != null)
                {
                    sources ??= new Set<PathKey>();
                    sources.Add(path);
                }
            }
            return true;
        });
        return (sources, extensions?.ToArray());
    }

    /// <summary>
    /// Go: <c>(*projectReferenceFileMapper).getContentMapperConfigForSource</c> — the config that owns a source path,
    /// regardless of whether the program loads that source or its declaration output.
    /// </summary>
    internal ParsedCommandLine getContentMapperConfigForSource(PathKey path)
    {
        var source = getProjectReferenceFromSource(path);
        if (source != null)
        {
            return source.Resolved;
        }
        return config;
    }

    /// <summary>Go: <c>(*projectReferenceFileMapper).getProjectReferenceFromOutputDts</c>.</summary>
    internal SourceOutputAndProjectReference getProjectReferenceFromOutputDts(PathKey path) =>
        outputDtsToProjectReference != null && outputDtsToProjectReference.TryGetValue(path, out var value) ? value : null;

    /// <summary>Go: <c>(*projectReferenceFileMapper).isSourceFromProjectReference</c>.</summary>
    internal bool isSourceFromProjectReference(PathKey path) =>
        useSourceOfProjectReference && getProjectReferenceFromSource(path) != null;

    /// <summary>Go: <c>(*projectReferenceFileMapper).getCompilerOptionsForFile</c>.</summary>
    internal CompilerOptions getCompilerOptionsForFile(HasFileName file)
    {
        var redirect = getRedirectParsedCommandLineForResolution(file);
        return ModuleUtil.GetCompilerOptionsWithRedirect(config.CompilerOptions(), redirect);
    }

    /// <summary>Go: <c>(*projectReferenceFileMapper).getRedirectParsedCommandLineForResolution</c>.</summary>
    internal ParsedCommandLine getRedirectParsedCommandLineForResolution(HasFileName file)
    {
        var (redirect, _) = getRedirectForResolution(file);
        return redirect;
    }

    /// <summary>Go: <c>(*projectReferenceFileMapper).getRedirectForResolution</c>.</summary>
    internal (ParsedCommandLine redirect, RootedFilePath fileName) getRedirectForResolution(HasFileName file)
    {
        var path = file.PathKey();
        if (file is SourceFile source && source.CanonicalSourceFile() != null)
        {
            path = source.CanonicalSourceFile().PathKey();
        }
        // Check if outputdts of source file from project reference
        var output = getProjectReferenceFromSource(path);
        if (output != null)
        {
            return (output.Resolved, output.Source);
        }

        // Source file from project reference
        var resultFromDts = getProjectReferenceFromOutputDts(path);
        if (resultFromDts != null)
        {
            return (resultFromDts.Resolved, resultFromDts.Source);
        }

        var (realpathDtsToSourceValue, _) = realpathDtsToSource.Load(path);
        if (realpathDtsToSourceValue != null)
        {
            return (realpathDtsToSourceValue.Resolved, realpathDtsToSourceValue.Source);
        }
        return (null, file.FileName());
    }

    /// <summary>Go: <c>(*projectReferenceFileMapper).getResolvedReferenceFor</c>.</summary>
    internal (ParsedCommandLine config, bool ok) getResolvedReferenceFor(PathKey path)
    {
        if (configToProjectReference != null && configToProjectReference.TryGetValue(path, out var config))
        {
            return (config, true);
        }
        return (null, false);
    }

    /// <summary>Go: <c>(*projectReferenceFileMapper).rangeResolvedProjectReference</c>.</summary>
    internal bool rangeResolvedProjectReference(ResolvedProjectReferenceCallback f)
    {
        if (config.ProjectReferences() is not { Length: > 0 })
        {
            return false;
        }
        var seenRef = CollectionsUtil.NewSetWithSizeHint<PathKey>(referencesInConfigFile?.Count ?? 0);
        var root = rootConfigPath();
        seenRef.Add(root);
        List<PathKey> refs = null;
        referencesInConfigFile?.TryGetValue(root, out refs);
        return rangeResolvedReferenceWorker(refs, f, config, seenRef);
    }

    /// <summary>Go: <c>(*projectReferenceFileMapper).rangeResolvedReferenceWorker</c>.</summary>
    internal bool rangeResolvedReferenceWorker(
        List<PathKey> references,
        ResolvedProjectReferenceCallback f,
        ParsedCommandLine parent,
        Set<PathKey> seenRef)
    {
        if (references == null)
        {
            return true;
        }
        for (int index = 0; index < references.Count; index++)
        {
            var path = references[index];
            if (!seenRef.AddIfAbsent(path))
            {
                continue;
            }
            configToProjectReference.TryGetValue(path, out var config);
            if (!f(path, config, parent, index))
            {
                return false;
            }
            referencesInConfigFile.TryGetValue(path, out var childRefs);
            if (!rangeResolvedReferenceWorker(childRefs, f, config, seenRef))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Go: <c>(*projectReferenceFileMapper).rangeResolvedProjectReferenceInChildConfig</c>.</summary>
    internal bool rangeResolvedProjectReferenceInChildConfig(ParsedCommandLine childConfig, ResolvedProjectReferenceCallback f)
    {
        if (childConfig == null || childConfig.ConfigFile == null)
        {
            return false;
        }
        var seenRef = CollectionsUtil.NewSetWithSizeHint<PathKey>(referencesInConfigFile?.Count ?? 0);
        seenRef.Add(childConfig.ConfigFile.SourceFile.PathKey());
        List<PathKey> refs = null;
        referencesInConfigFile?.TryGetValue(childConfig.ConfigFile.SourceFile.PathKey(), out refs);
        return rangeResolvedReferenceWorker(refs, f, config, seenRef);
    }
}

/// <summary>
/// Go: <c>compiler.projectReferenceFileMapperBuilder</c> (embeds *projectReferenceFileMapper; the embedded value is
/// <see cref="mapper"/> here, and the promoted methods the loader uses are forwarded).
/// </summary>
internal sealed class projectReferenceFileMapperBuilder
{
    internal projectReferenceFileMapper mapper;
    internal IResolutionHost host;

    internal bool useSourceOfProjectReference => mapper.useSourceOfProjectReference;

    internal ParsedCommandLine config => mapper.config;

    internal SourceOutputAndProjectReference getProjectReferenceFromSource(PathKey path) => mapper.getProjectReferenceFromSource(path);

    internal SourceOutputAndProjectReference getProjectReferenceFromOutputDts(PathKey path) => mapper.getProjectReferenceFromOutputDts(path);

    internal ParsedCommandLine getContentMapperConfigForSource(PathKey path) => mapper.getContentMapperConfigForSource(path);

    /// <summary>Go: <c>(*projectReferenceFileMapperBuilder).getParseFileRedirect</c>.</summary>
    internal (RootedFilePath fileName, PathKey path) getParseFileRedirect(HasFileName file)
    {
        if (useSourceOfProjectReference && getProjectReferenceFromOutputDts(file.PathKey()) == null)
        {
            resolveSymlink(file);
        }
        return mapper.getParseFileRedirect(file);
    }

    /// <summary>Go: <c>(*projectReferenceFileMapperBuilder).getRedirectForResolution</c>.</summary>
    internal (ParsedCommandLine redirect, RootedFilePath fileName) getRedirectForResolution(HasFileName file)
    {
        if (getProjectReferenceFromSource(file.PathKey()) == null && getProjectReferenceFromOutputDts(file.PathKey()) == null)
        {
            resolveSymlink(file);
        }
        return mapper.getRedirectForResolution(file);
    }

    /// <summary>Go: <c>(*projectReferenceFileMapperBuilder).getCompilerOptionsForFile</c>.</summary>
    internal CompilerOptions getCompilerOptionsForFile(HasFileName file)
    {
        var (redirect, _) = getRedirectForResolution(file);
        return ModuleUtil.GetCompilerOptionsWithRedirect(config.CompilerOptions(), redirect);
    }

    /// <summary>Go: <c>(*projectReferenceFileMapperBuilder).getRedirectParsedCommandLineForResolution</c>.</summary>
    internal ParsedCommandLine getRedirectParsedCommandLineForResolution(HasFileName file)
    {
        var (redirect, _) = getRedirectForResolution(file);
        return redirect;
    }

    /// <summary>Go: <c>(*projectReferenceFileMapperBuilder).resolveSymlink</c>.</summary>
    internal void resolveSymlink(HasFileName file)
    {
        // If preserveSymlinks is true, module resolution wont jump the symlink
        // but the resolved real path may be the .d.ts from project reference
        // Note:: Currently we try the real path only if the
        // file is from node_modules to avoid having to run real path on all file paths
        var path = file.PathKey();
        var (_, ok) = mapper.realpathDtsToSource.Load(path);
        if (ok)
        {
            return;
        }
        if (config.ResolvedProjectReferencePaths() is { Length: > 0 } && config.CompilerOptions().PreserveSymlinks == Tristate.TSTrue)
        {
            var fileName = file.FileName();
            if (!fileName.ContainsLowercaseDirectorySequence("/node_modules/"))
            {
                mapper.realpathDtsToSource.Store(path, null);
            }
            else
            {
                var realDeclarationPath = host.FS().CaseSensitivity().PathKey(host.FS().Realpath(fileName.AsPath()));
                if (realDeclarationPath == path)
                {
                    mapper.realpathDtsToSource.Store(path, null);
                }
                else
                {
                    mapper.realpathDtsToSource.Store(path, getProjectReferenceFromOutputDts(realDeclarationPath));
                }
            }
        }
    }
}
