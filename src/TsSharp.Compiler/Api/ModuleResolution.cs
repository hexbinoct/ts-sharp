// Ported from TypeScript v7.1.2: tsc/internal/api/module_resolution.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Core;
using TsSharp.Ipc;
using TsSharp.Json;
using TsSharp.Localization;
using TsSharp.Lsp.LsProto;
using TsSharp.Module;
using TsSharp.Projects;
using TsSharp.Semver;
using TsSharp.TsPath;

namespace TsSharp.Api;

public sealed partial class Session
{
    private readonly ConcurrentDictionary<ulong, ModuleResolverRegistration> moduleResolvers = new();
    private ulong moduleResolverID;

    /// <summary>
    /// The programs that are being made with a callback: the client may ask to resolve names as in one of them while it
    /// answers the callback.
    /// </summary>
    internal readonly ConcurrentDictionary<ulong, ProgramResolutionContext> programResolutionContexts = new();
    private ulong programResolutionContextID;

    /// <summary>What a client wants module names resolved with: options, results it knows, and a callback for others.</summary>
    internal sealed record ModuleResolverRegistration(ulong ID, CompilerOptions CompilerOptions, StaticResolutions? Resolutions, string Callback)
    {
        public IResolver WithResolutions(IResolver resolver) => Resolutions is null ? resolver : StaticResolver.NewStaticResolver(resolver, Resolutions);
    }

    internal sealed class ProgramResolutionContext(ResolverOptions options, ulong registrationID, IResolver resolver)
    {
        private readonly Dictionary<ulong, IResolver> resolvers = new() { [registrationID] = resolver };

        public IResolver ResolverFor(ModuleResolverRegistration registration)
        {
            lock (resolvers)
            {
                if (!resolvers.TryGetValue(registration.ID, out IResolver? resolver))
                {
                    resolver = ModuleUtil.NewResolver(WithCompilerOptions(options, registration.CompilerOptions));
                    resolvers.Add(registration.ID, resolver);
                }
                return resolver;
            }
        }
    }

    private static ResolverOptions WithCompilerOptions(ResolverOptions options, CompilerOptions compilerOptions) => new()
    {
        Host = options.Host,
        CompilerOptions = compilerOptions,
        TypingsLocation = options.TypingsLocation,
        ProjectName = options.ProjectName,
        ContentMappers = options.ContentMappers,
        PackageJsonCache = options.PackageJsonCache,
    };

    /// <summary>Makes the resolver of a program that is to be made with the one of a client.</summary>
    internal sealed class ClientModuleResolverFactory(Session session, ModuleResolverRegistration registration) : ModuleResolverFactory
    {
        public (IResolver resolver, Action cleanup) NewResolver(Context ctx, ResolverOptions options)
        {
            options = WithCompilerOptions(options, registration.CompilerOptions);
            IResolver fallback = ModuleUtil.NewResolver(options);
            if (registration.Callback == "")
            {
                return (registration.WithResolutions(fallback), static () => { });
            }
            ulong contextID = Interlocked.Increment(ref session.programResolutionContextID);
            session.programResolutionContexts[contextID] = new ProgramResolutionContext(options, registration.ID, fallback);
            return (registration.WithResolutions(new CallbackModuleResolver(session, ctx, registration.Callback, 0, contextID, fallback)),
                () => session.programResolutionContexts.TryRemove(contextID, out _));
        }
    }

    /// <summary>Asks the client for the modules, and another resolver for everything else.</summary>
    private sealed class CallbackModuleResolver(Session session, Context ctx, string callback, ulong snapshot, ulong inProgressSnapshot, IResolver fallback) : IResolver
    {
        public RootedDirectoryPath BaseDirectory() => fallback.BaseDirectory();

        public (Module.ResolvedModule? module, DiagAndArgs[]? traces, Exception? err) ResolveModuleName(
            string moduleName, RootedFilePath containingFile, ModuleKind resolutionMode, IResolvedProjectReference? redirectedReference) =>
            ResolveModuleNameFromDirectory(moduleName, containingFile.Directory(), resolutionMode);

        public (Module.ResolvedModule? module, DiagAndArgs[]? traces, Exception? err) ResolveModuleNameFromDirectory(
            string moduleName, RootedDirectoryPath containingDirectory, ModuleKind resolutionMode)
        {
            (JsonValue result, Exception? err) = session.conn!.Call(ctx, callback, new ResolveModuleNameCallbackParams
            {
                ModuleName = moduleName,
                ContainingDirectory = containingDirectory.AsString(),
                Snapshot = snapshot != 0 ? snapshot : null,
                InProgressSnapshot = inProgressSnapshot != 0 ? inProgressSnapshot : null,
                ResolutionMode = resolutionMode,
            });
            if (err is not null)
            {
                return (null, null, GoErrors.Errorf("resolveModuleName callback failed: " + err.Message, err));
            }
            if (result.IsNil || result.Utf8.Span.SequenceEqual("null"u8))
            {
                return default;
            }
            (StaticModuleResolution resolution, err) = LspJson.Unmarshal<StaticModuleResolution>(result.Utf8.Span);
            return err is not null
                ? (null, null, GoErrors.Errorf("invalid resolveModuleName callback result: " + err.Message, err))
                : (session.ToResolvedModule(resolution), null, null);
        }

        public (Module.ResolvedTypeReferenceDirective directive, DiagAndArgs[]? traces) ResolveTypeReferenceDirective(
            string typeReferenceDirectiveName, RootedFilePath containingFile, ModuleKind resolutionMode, IResolvedProjectReference? redirectedReference) =>
            fallback.ResolveTypeReferenceDirective(typeReferenceDirectiveName, containingFile, resolutionMode, redirectedReference);

        public ResolutionData GetResolutionData() => fallback.GetResolutionData();
    }

    private StaticResolutions? CompileModuleResolutions(ModuleResolutionSpec? spec)
    {
        if (spec is null)
        {
            return null;
        }
        bool fallbackToResolution = spec.Fallback switch
        {
            "resolve" => true,
            "unresolved" => false,
            _ => throw RequestException.Client($"invalid module resolution fallback {SemverUtil.GoQuote(spec.Fallback)}"),
        };
        var entries = new StaticResolutionEntry[spec.Entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            ModuleResolutionEntry entry = spec.Entries[i] ?? throw RequestException.Client($"module resolution entry {i} is null");
            if (entry.ModuleName == "")
            {
                throw RequestException.Client($"module resolution entry {i} has an empty moduleName");
            }
            if (entry.Result is null)
            {
                throw RequestException.Client($"module resolution entry {i} has no result");
            }
            if (entry.ResolutionMode is { } mode && !IsResolutionMode(mode))
            {
                throw RequestException.Client($"module resolution entry {i} has invalid resolutionMode {mode.String()}");
            }
            entries[i] = new StaticResolutionEntry
            {
                ModuleName = entry.ModuleName,
                ContainingDirectory = entry.ContainingDirectory is { } directory ? ToDirectory(directory) : default,
                ResolutionMode = entry.ResolutionMode,
                Result = ToResolvedModule(entry.Result),
            };
        }
        (StaticResolutions? resolutions, Exception? err) = StaticResolutions.NewStaticResolutions(entries, fallbackToResolution, GetCurrentDirectory(), caseSensitivity);
        return err is null ? resolutions : throw RequestException.Client(err);
    }

    private static bool IsResolutionMode(ModuleKind mode) => mode is ModuleKind.None or ModuleKind.CommonJS or ModuleKind.ESNext;

    /// <summary>A directory that came as a document.</summary>
    private RootedDirectoryPath ToDirectory(DocumentIdentifier directory) => TsPathUtil.ToRootedDirectoryPath(ToFileName(directory).AsString(), GetCurrentDirectory());

    private Module.ResolvedModule? ToResolvedModule(StaticModuleResolution? resolution)
    {
        if (resolution?.ResolvedFileName is not { } resolved)
        {
            return null;
        }
        RootedFilePath fileName = ToFileName(resolved);
        RootedFilePath originalPath = resolution.OriginalPath is { } original ? ToFileName(original) : default;
        return new Module.ResolvedModule
        {
            ResolvedFileName = fileName,
            ResolvedPath = PathKey(fileName),
            OriginalPath = originalPath,
            Extension = fileName.Extension(),
            IsCustomResolution = true,
            IsExternalLibraryImport = (originalPath.IsEmpty ? fileName : originalPath).AsString().Contains("/node_modules/", StringComparison.Ordinal),
            PackageId = resolution.PackageID is not { } id ? default : new Module.PackageId
            {
                Name = id.Name,
                SubModuleName = id.SubModuleName,
                Version = id.Version,
                PeerDependencies = id.PeerDependencies,
            },
        };
    }

    private ModuleResolverRegistration GetModuleResolver(ulong resolver) =>
        moduleResolvers.TryGetValue(resolver, out ModuleResolverRegistration? registration) ? registration : throw RequestException.Client($"module resolver {resolver} not found");

    private ModuleResolverFactory? GetModuleResolverFactory(CreateProgramOptions options)
    {
        if (options.ModuleResolver == 0)
        {
            return null;
        }
        ModuleResolverRegistration registration = GetModuleResolver(options.ModuleResolver);
        return registration.Callback == "" || conn is not null
            ? new ClientModuleResolverFactory(this, registration)
            : throw RequestException.Client("API connection is not initialized");
    }

    private static void ThrowIfModuleResolutionFailed(Snapshot snapshot)
    {
        foreach (Project project in snapshot.ProjectCollection.Projects())
        {
            if (project.Program?.ModuleResolutionError() is { } err)
            {
                throw new RequestException(err);
            }
        }
    }

    private object CreateModuleResolver(CreateModuleResolverParams @params)
    {
        StaticResolutions? resolutions = CompileModuleResolutions(@params.ModuleResolutions);
        ulong resolver = Interlocked.Increment(ref moduleResolverID);
        moduleResolvers[resolver] = new ModuleResolverRegistration(resolver, @params.CompilerOptions, resolutions, @params.ResolveModuleNameCallback);
        return resolver;
    }

    private object? ReleaseModuleResolver(ReleaseModuleResolverParams @params) =>
        moduleResolvers.TryRemove(@params.Resolver, out _) ? null : throw RequestException.Client($"module resolver {@params.Resolver} not found");

    private ResolveModuleNameResult ResolveModuleName(Context ctx, ResolveModuleNameParams @params)
    {
        if (@params.ModuleName == "")
        {
            throw RequestException.Client("moduleName is empty");
        }
        ModuleKind mode = ParseResolutionMode(@params.ResolutionMode);
        IResolver resolver = ModuleResolverForRequest(ctx, @params.Resolver, @params.Snapshot, @params.InProgressSnapshot);
        (Module.ResolvedModule? result, DiagAndArgs[]? trace, Exception? err) = resolver.ResolveModuleNameFromDirectory(@params.ModuleName, ToDirectory(@params.ContainingDirectory), mode);
        return err is null ? new ResolveModuleNameResult { ResolvedModule = Response(result), Trace = TraceText(trace) } : throw new RequestException(err);
    }

    private ResolveTypeReferenceDirectiveResult ResolveTypeReferenceDirective(Context ctx, ResolveTypeReferenceDirectiveParams @params)
    {
        if (@params.TypeReferenceDirectiveName == "")
        {
            throw RequestException.Client("typeReferenceDirectiveName is empty");
        }
        if (@params.ContainingFile.ToString() == "")
        {
            throw RequestException.Client("containingFile is empty");
        }
        ModuleKind mode = ParseResolutionMode(@params.ResolutionMode);
        IResolver resolver = ModuleResolverForRequest(ctx, @params.Resolver, @params.Snapshot, @params.InProgressSnapshot);
        (Module.ResolvedTypeReferenceDirective result, DiagAndArgs[]? trace) = resolver.ResolveTypeReferenceDirective(@params.TypeReferenceDirectiveName, ToFileName(@params.ContainingFile), mode, null);
        return new ResolveTypeReferenceDirectiveResult { ResolvedTypeReferenceDirective = Response(result), Trace = TraceText(trace) };
    }

    private static string[] TraceText(DiagAndArgs[]? trace) => Array.ConvertAll(trace ?? [], static entry => entry.Message.Localize(Locale.Default, entry.Args));

    private static ModuleKind ParseResolutionMode(ModuleKind? mode) =>
        mode is not { } value ? ModuleKind.None : IsResolutionMode(value) ? value : throw RequestException.Client($"invalid resolutionMode {value.String()}");

    private IResolver ModuleResolverForRequest(Context ctx, ulong id, ulong snapshot, ulong inProgressSnapshot)
    {
        ModuleResolverRegistration registration = GetModuleResolver(id);
        if (snapshot != 0 && inProgressSnapshot != 0)
        {
            throw RequestException.Client("snapshot and inProgressSnapshot are mutually exclusive");
        }
        IResolver resolver;
        if (inProgressSnapshot != 0)
        {
            resolver = programResolutionContexts.TryGetValue(inProgressSnapshot, out ProgramResolutionContext? context)
                ? context.ResolverFor(registration)
                : throw RequestException.Client($"in-progress snapshot {inProgressSnapshot} not found");
        }
        else
        {
            var options = new ResolverOptions { Host = this, CompilerOptions = registration.CompilerOptions };
            if (snapshot != 0)
            {
                Snapshot host = GetSnapshot(snapshot).Snapshot;
                options.Host = host;
                options.ContentMappers = new ContentMapperResolution { Extensions = host.ContentMapperExtensions() };
                RootedFilePath configPath = registration.CompilerOptions.ConfigFilePath;
                if (!configPath.IsEmpty && host.ConfigFileRegistry.GetConfig(PathKey(configPath)) is { } config)
                {
                    options.ContentMappers = new ContentMapperResolution { Extensions = config.ContentMapperExtensions(), FileMatcher = config.ContentMapperFileMatcher() };
                }
            }
            resolver = ModuleUtil.NewResolver(options);
        }
        return registration.WithResolutions(registration.Callback == ""
            ? resolver
            : new CallbackModuleResolver(this, ctx, registration.Callback, snapshot, inProgressSnapshot, resolver));
    }

    private static ResolvedModule? Response(Module.ResolvedModule? resolution) => !resolution.IsResolved() ? null : new ResolvedModule
    {
        ResolvedFileName = resolution!.ResolvedFileName.AsString(),
        OriginalPath = resolution.OriginalPath.AsString(),
        Extension = resolution.Extension,
        ResolvedUsingTsExtension = resolution.ResolvedUsingTsExtension,
        ResolvedUsingExtraExtensions = resolution.ResolvedUsingExtraExtensions,
        PackageId = Responses.PackageID(resolution.PackageId),
        IsExternalLibraryImport = resolution.IsExternalLibraryImport,
        AlternateResult = resolution.AlternateResult.AsString(),
    };

    private static ResolvedTypeReferenceDirective? Response(Module.ResolvedTypeReferenceDirective? resolution) => resolution is null || !resolution.IsResolved() ? null : new ResolvedTypeReferenceDirective
    {
        Primary = resolution.Primary,
        ResolvedFileName = resolution.ResolvedFileName.AsString(),
        OriginalPath = resolution.OriginalPath.AsString(),
        PackageId = Responses.PackageID(resolution.PackageId),
        IsExternalLibraryImport = resolution.IsExternalLibraryImport,
    };
}
