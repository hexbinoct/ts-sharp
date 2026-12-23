// Ported from TypeScript v7.1.2: tsc/internal/project/ata/ata.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.PackageJsonParsing;
using TsSharp.Projects.Logging;
using TsSharp.Semver;
using TsSharp.TsPath;
using TsSharp.Vfs;
using ProjectID = TsSharp.LanguageServices.AutoImport.ProjectID;
using Version = TsSharp.Semver.Version;

namespace TsSharp.Projects.Ata;

/// <summary>What the installation of typings for a project depends on.</summary>
public sealed class TypingsInfo
{
    public TypeAcquisition? TypeAcquisition;
    public CompilerOptions? CompilerOptions;
    public Set<string>? UnresolvedImports;

    public bool Equals(TypingsInfo other) =>
        Core.TypeAcquisition.AreEqual(TypeAcquisition, other.TypeAcquisition) &&
        CompilerOptions!.GetAllowJS() == other.CompilerOptions!.GetAllowJS() &&
        UnresolvedImports.SetEquals(other.UnresolvedImports);
}

public sealed record CachedTyping(RootedFilePath TypingsLocation, Version? Version);

public sealed record TypingsInstallerOptions(RootedDirectoryPath TypingsLocation, int ThrottleLimit);

public interface NpmExecutor
{
    /// <summary>Must not hold a thread while npm runs.</summary>
    Task<(string output, Exception? err)> NpmInstall(Context ctx, RootedDirectoryPath cwd, string[] args);
}

public sealed class TypingsInstallRequest
{
    public required ProjectID ProjectID { get; init; }
    public required TypingsInfo TypingsInfo { get; init; }
    public required RootedFilePath[] FileNames { get; init; }
    public required RootedDirectoryPath ProjectRootPath { get; init; }
    public required IFS FS { get; init; }
    public required Logger? Logger { get; init; }
}

public sealed record TypingsInstallResult(RootedFilePath[] TypingsFiles, RootedPath[] FilesToWatch);

/// <remarks>
/// DIVERGENCE: asynchronous. Go blocks a goroutine while npm runs, or while other installations have all slots; here no
/// thread waits for either.
/// </remarks>
public sealed class TypingsInstaller(TypingsInstallerOptions options, IFS fs, NpmExecutor npmExecutor)
{
    // !!! sheetal currently we use latest instead of core.VersionMajorMinor()
    private const string tsVersionToUse = "latest";

    private readonly RootedDirectoryPath typingsLocation = options.TypingsLocation;
    private readonly SemaphoreSlim initGate = new(1);
    private bool isInitialized;
    private readonly SyncMap<string, CachedTyping> packageNameToTypingLocation = new();
    private readonly SyncMap<string, bool> missingTypingsSet = new();
    private Dictionary<string, Dictionary<string, string>> typesRegistry = [];
    private int installRunCount;
    private readonly SemaphoreSlim concurrencySemaphore = new(options.ThrottleLimit);

    private sealed class ResolutionHost(IFS fs, RootedDirectoryPath currentDirectory) : IResolutionHost
    {
        public IFS FS() => fs;

        public RootedDirectoryPath GetCurrentDirectory() => currentDirectory;
    }

    public async Task<bool> IsKnownTypesPackageName(string name, IFS fs, Logger? logger)
    {
        // We want to avoid looking this up in the registry as that is expensive. So first check that it's actually an NPM package.
        if (AtaUtil.ValidatePackageName(name).result != NameValidationResult.NameOk) return false;
        // Strada did this lazily - is that needed here to not waiting on and returning false on first request
        await init(Context.Background, fs, logger).ConfigureAwait(false);
        return typesRegistry.ContainsKey(name);
    }

    public async Task<(TypingsInstallResult? result, Exception? err)> InstallTypings(Context ctx, TypingsInstallRequest request)
    {
        await init(ctx, request.FS, request.Logger).ConfigureAwait(false);
        (List<RootedFilePath> typingsFiles, List<string> newTypingNames, List<RootedPath> filesToWatch) = AtaUtil.DiscoverTypings(
            request.FS, request.Logger, request.TypingsInfo, request.FileNames, request.ProjectRootPath, packageNameToTypingLocation, typesRegistry);

        int requestId = Interlocked.Increment(ref installRunCount);
        // install typings
        if (newTypingNames.Count > 0)
        {
            string[] filteredTypings = filterTypings(request.Logger, newTypingNames);
            if (filteredTypings.Length != 0)
            {
                (RootedFilePath[]? installed, Exception? err) = await installTypings(ctx, requestId, filteredTypings, request.Logger).ConfigureAwait(false);
                if (err is not null) return (null, err);
                typingsFiles.AddRange(installed!);
            }
            else
            {
                request.Logger?.Log("ATA:: All typings are known to be missing or invalid - no need to install more typings");
            }
        }
        else
        {
            request.Logger?.Log("ATA:: No new typings were requested as a result of typings discovery");
        }

        typingsFiles.Sort(static (a, b) => a.Compare(b));
        filesToWatch.Sort(static (a, b) => StringUtil.CompareCodePoints(a.AsString(), b.AsString()));
        request.Logger?.Log("ATA:: Got install request for: " + request.ProjectID.String());
        return (new TypingsInstallResult([.. typingsFiles], [.. filesToWatch]), null);
    }

    private async Task<(RootedFilePath[]? typingsFiles, Exception? err)> installTypings(Context ctx, int requestID, string[] filteredTypings, Logger? logger)
    {
        var scopedTypings = new string[filteredTypings.Length];
        for (int i = 0; i < filteredTypings.Length; i++)
        {
            scopedTypings[i] = $"@types/{filteredTypings[i]}@{tsVersionToUse}"; // @tscore.VersionMajorMinor) // This is normally @tsVersionMajorMinor but for now lets use latest
        }

        if (await installWorker(ctx, requestID, scopedTypings, logger).ConfigureAwait(false))
        {
            logger?.Log($"ATA:: Installed typings {AtaUtil.show(scopedTypings)}");
            var installedTypingFiles = new List<RootedFilePath>();
            IResolver resolver = newResolver();
            foreach (string packageName in filteredTypings)
            {
                RootedFilePath typingFile = typingToFileName(resolver, packageName);
                if (typingFile.IsEmpty)
                {
                    logger?.Log($"ATA:: Failed to find typing file for package '{packageName}'");
                    missingTypingsSet.Store(packageName, true);
                    continue;
                }

                // packageName is guaranteed to exist in typesRegistry by filterTypings
                packageNameToTypingLocation.Store(packageName, new CachedTyping(typingFile, AtaUtil.AvailableVersion(typesRegistry[packageName])));
                installedTypingFiles.Add(typingFile);
            }
            logger?.Log($"ATA:: Installed typing files {AtaUtil.show(installedTypingFiles)}");
            return ([.. installedTypingFiles], null);
        }

        logger?.Log($"ATA:: install request failed, marking packages as missing to prevent repeated requests: {AtaUtil.show(filteredTypings)}");
        foreach (string typing in filteredTypings) missingTypingsSet.Store(typing, true);
        return (null, GoErrors.New("npm install failed"));
    }

    private async Task<bool> installWorker(Context ctx, int requestId, string[] packageNames, Logger? logger)
    {
        logger?.Log($"ATA:: #{requestId} with cwd: {typingsLocation} arguments: {AtaUtil.show(packageNames)}");
        Exception? err = await AtaUtil.InstallNpmPackages(packageNames, concurrencySemaphore, async names =>
        {
            string[] npmArgs = ["install", "--ignore-scripts", .. names, "--save-dev", "--user-agent=\"typesInstaller/" + CoreUtil.Version() + "\""];
            (string output, Exception? err) = await npmExecutor.NpmInstall(ctx, typingsLocation, npmArgs).ConfigureAwait(false);
            if (err is not null) logger?.Log($"ATA:: Output is: {output}");
            return err;
        }).ConfigureAwait(false);
        logger?.Log($"TI:: npm install #{requestId} completed");
        return err is null;
    }

    private string[] filterTypings(Logger? logger, List<string> typingsToInstall)
    {
        var result = new List<string>();
        foreach (string typing in typingsToInstall)
        {
            string typingKey = ModuleUtil.MangleScopedPackageName(typing);
            if (missingTypingsSet.TryLoad(typingKey, out _))
            {
                logger?.Log($"ATA:: '{typing}':: '{typingKey}' is in missingTypingsSet - skipping...");
                continue;
            }
            (NameValidationResult validationResult, string name, bool isScopeName) = AtaUtil.ValidatePackageName(typing);
            if (validationResult != NameValidationResult.NameOk)
            {
                // add typing name to missing set so we won't process it again
                missingTypingsSet.Store(typingKey, true);
                logger?.Log("ATA:: " + AtaUtil.RenderPackageNameValidationFailure(typing, validationResult, name, isScopeName));
                continue;
            }
            if (!typesRegistry.TryGetValue(typingKey, out Dictionary<string, string>? typesRegistryEntry))
            {
                logger?.Log($"ATA:: '{typing}':: Entry for package '{typingKey}' does not exist in local types registry - skipping...");
                continue;
            }
            if (packageNameToTypingLocation.TryLoad(typingKey, out CachedTyping? typingLocation) && AtaUtil.IsTypingUpToDate(typingLocation, typesRegistryEntry))
            {
                logger?.Log($"ATA:: '{typing}':: '{typingKey}' already has an up-to-date typing - skipping...");
                continue;
            }
            result.Add(typingKey);
        }
        return [.. result];
    }

    private async Task init(Context ctx, IFS fs, Logger? logger)
    {
        if (Volatile.Read(ref isInitialized)) return;
        await initGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (isInitialized) return;
            logger?.Log("ATA:: Global cache location '" + typingsLocation.AsString() + "'"); //, safe file path '" + safeListPath + "', types map path '" + typesMapLocation + "`")
            processCacheLocation(fs, logger);

            ensureTypingsLocationExists(fs, logger);
            logger?.Log("ATA:: Updating types-registry@latest npm package...");
            (_, Exception? err) = await npmExecutor.NpmInstall(ctx, typingsLocation, ["install", "--ignore-scripts", "types-registry@latest"]).ConfigureAwait(false);
            logger?.Log(err is null ? "ATA:: Updated types-registry npm package" : $"ATA:: Error updating types-registry package: {err.Message}");
            typesRegistry = loadTypesRegistryFile(fs, logger);
            Volatile.Write(ref isInitialized, true);
        }
        finally
        {
            initGate.Release();
        }
    }

    private void processCacheLocation(IFS fs, Logger? logger)
    {
        logger?.Log("ATA:: Processing cache location " + typingsLocation.AsString());
        RootedFilePath packageJson = typingsLocation.ResolveFile("package.json");
        RootedFilePath packageLockJson = typingsLocation.ResolveFile("package-lock.json");
        logger?.Log("ATA:: Trying to find '" + packageJson.AsString() + "'...");
        if (fs.FileExists(packageJson) && fs.FileExists(packageLockJson))
        {
            JsonNode? npmConfig = readJson(fs, logger, packageJson);
            JsonNode? npmLock = readJson(fs, logger, packageLockJson);

            // !!! sheetal strada uses Node10
            IResolver resolver = newResolver();
            if (member(npmConfig, "devDependencies") is { Kind: JsonKind.Object } devDependencies)
            {
                JsonNode? packages = member(npmLock, "packages");
                JsonNode? dependencies = member(npmLock, "dependencies");
                foreach ((string key, _) in devDependencies.Members!)
                {
                    JsonNode? npmLockValue = member(packages, "node_modules/" + key) ?? member(dependencies, key);
                    if (npmLockValue is null)
                    {
                        // if package in package.json but not package-lock.json, skip adding to cache so it is reinstalled on next use
                        continue;
                    }

                    // key is @types/<package name>
                    string packageName = TsPathUtil.GetBaseFileName(key);
                    if (packageName == "") continue;

                    RootedFilePath typingFile = typingToFileName(resolver, packageName);
                    if (typingFile.IsEmpty)
                    {
                        missingTypingsSet.Store(packageName, true);
                        continue;
                    }

                    if (packageNameToTypingLocation.TryLoad(packageName, out CachedTyping? existingTypingFile))
                    {
                        if (existingTypingFile.TypingsLocation == typingFile) continue;
                        logger?.Log("ATA:: New typing for package " + packageName + " from " + typingFile.AsString() + " conflicts with existing typing file " + existingTypingFile.TypingsLocation.AsString());
                    }
                    logger?.Log("ATA:: Adding entry into typings cache: " + packageName + " => " + typingFile.AsString());
                    if (member(npmLockValue, "version") is not { Kind: JsonKind.String, String: { Length: > 0 } version }) continue;
                    packageNameToTypingLocation.Store(packageName, new CachedTyping(typingFile, SemverUtil.MustParse(version)));
                }
            }
        }
        logger?.Log("ATA:: Finished processing cache location " + typingsLocation.AsString());
    }

    private static JsonNode? readJson(IFS fs, Logger? logger, RootedFilePath location)
    {
        (string contents, _) = fs.ReadFile(location);
        logger?.Log("ATA:: Loaded content of " + location.AsString() + ": " + contents);
        return JsonParser.Parse(contents).node;
    }

    private static JsonNode? member(JsonNode? node, string name)
    {
        if (node is not { Kind: JsonKind.Object }) return null;
        foreach ((string memberName, JsonNode value) in node.Members!)
        {
            if (memberName == name) return value;
        }
        return null;
    }

    private void ensureTypingsLocationExists(IFS fs, Logger? logger)
    {
        RootedFilePath npmConfigPath = typingsLocation.ResolveFile("package.json");
        logger?.Log("ATA:: Npm config file: " + npmConfigPath.AsString());
        if (!fs.FileExists(npmConfigPath))
        {
            logger?.Log($"ATA:: Npm config file: '{npmConfigPath}' is missing, creating new one...");
            if (fs.WriteFile(npmConfigPath, "{ \"private\": true }") is { } err) logger?.Log($"ATA:: Npm config file write failed: {err.Message}");
        }
    }

    private IResolver newResolver() => ModuleUtil.NewResolver(new ResolverOptions
    {
        Host = new ResolutionHost(fs, typingsLocation),
        CompilerOptions = new CompilerOptions { ModuleResolution = ModuleResolutionKind.NodeNext },
    });

    private RootedFilePath typingToFileName(IResolver resolver, string packageName)
    {
        RootedFilePath containingFile = typingsLocation.ResolveFile("index.d.ts");
        return resolver.ResolveModuleName(packageName, containingFile, ModuleKind.None, null).module?.ResolvedFileName ?? default;
    }

    private Dictionary<string, Dictionary<string, string>> loadTypesRegistryFile(IFS fs, Logger? logger)
    {
        RootedFilePath typesRegistryFile = typingsLocation.ResolveFile("node_modules/types-registry/index.json");
        (string typesRegistryFileContents, bool ok) = fs.ReadFile(typesRegistryFile);
        if (!ok)
        {
            logger?.Log($"ATA:: Error reading types registry file '{typesRegistryFile}'");
            return [];
        }
        (JsonNode? node, Exception? err) = JsonParser.Parse(typesRegistryFileContents);
        if (err is null && member(node, "entries") is { Kind: JsonKind.Object } entries)
        {
            var registry = new Dictionary<string, Dictionary<string, string>>(entries.Members!.Length);
            foreach ((string name, JsonNode value) in entries.Members)
            {
                (Dictionary<string, string>? distTags, err) = JsonParser.DecodeStringMap(value);
                if (err is not null) break;
                registry[name] = distTags ?? [];
            }
            if (err is null) return registry;
        }
        logger?.Log($"ATA:: Error when loading types registry file '{typesRegistryFile}': {err?.Message}");
        return [];
    }
}

public static partial class AtaUtil
{
    /// <summary>One command line can have 8000 characters: more packages than that need several commands.</summary>
    internal static async Task<Exception?> InstallNpmPackages(string[] packageNames, SemaphoreSlim concurrencySemaphore, Func<string[], Task<Exception?>> installPackages)
    {
        var commands = new List<Task<Exception?>>();
        int currentCommandStart = 0;
        int currentCommandEnd = 0;
        int currentCommandSize = 100;
        foreach (string packageName in packageNames)
        {
            currentCommandSize += packageName.Length + 1;
            if (currentCommandSize < 8000)
            {
                currentCommandEnd++;
            }
            else
            {
                commands.Add(run(packageNames[currentCommandStart..currentCommandEnd]));
                currentCommandStart = currentCommandEnd;
                currentCommandSize = 100 + packageName.Length + 1;
                currentCommandEnd++;
            }
        }
        // Handle the final batch
        if (currentCommandStart < packageNames.Length) commands.Add(run(packageNames[currentCommandStart..currentCommandEnd]));

        foreach (Exception? err in await Task.WhenAll(commands).ConfigureAwait(false))
        {
            if (err is not null) return err;
        }
        return null;

        async Task<Exception?> run(string[] packages)
        {
            await concurrencySemaphore.WaitAsync().ConfigureAwait(false);
            try
            {
                return await installPackages(packages).ConfigureAwait(false);
            }
            finally
            {
                concurrencySemaphore.Release();
            }
        }
    }
}
