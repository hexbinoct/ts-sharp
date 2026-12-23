// Ported from TypeScript v7.1.2: tsc/internal/project/ata/discovertypings.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.PackageJsonParsing;
using TsSharp.Projects.Logging;
using TsSharp.Semver;
using TsSharp.TsPath;
using TsSharp.Vfs;
using TsSharp.Vfs.VfsMatch;
using Version = TsSharp.Semver.Version;

namespace TsSharp.Projects.Ata;

public static partial class AtaUtil
{
    internal static bool IsTypingUpToDate(CachedTyping cachedTyping, Dictionary<string, string> availableTypingVersions) =>
        AvailableVersion(availableTypingVersions).Compare(cachedTyping.Version) <= 0;

    internal static Version AvailableVersion(Dictionary<string, string> distTags) =>
        SemverUtil.MustParse(distTags.TryGetValue("ts" + CoreUtil.VersionMajorMinor(), out string? useVersion) ? useVersion : distTags.GetValueOrDefault("latest", ""));

    public static (List<RootedFilePath> cachedTypingPaths, List<string> newTypingNames, List<RootedPath> filesToWatch) DiscoverTypings(
        IFS fs,
        Logger? logger,
        TypingsInfo typingsInfo,
        RootedFilePath[] fileNames,
        RootedDirectoryPath projectRootPath,
        SyncMap<string, CachedTyping> packageNameToTypingLocation,
        Dictionary<string, Dictionary<string, string>> typesRegistry)
    {
        // A typing name to typing file path mapping
        var inferredTypings = new Dictionary<string, RootedFilePath>();
        var filesToWatch = new List<RootedPath>();

        // Only infer typings for .js and .jsx files
        fileNames = Array.FindAll(fileNames, static fileName => fileName.HasJSFileExtension());

        if (typingsInfo.TypeAcquisition!.Include is { } include)
        {
            addInferredTypings(logger, inferredTypings, include, "Explicitly included types");
        }

        // Directories to search for package.json, bower.json and other typing information
        if (typingsInfo.CompilerOptions!.Types is null)
        {
            var possibleSearchDirs = new HashSet<RootedDirectoryPath>();
            foreach (RootedFilePath fileName in fileNames) possibleSearchDirs.Add(fileName.Directory());
            possibleSearchDirs.Add(projectRootPath);
            foreach (RootedDirectoryPath searchDir in possibleSearchDirs)
            {
                addTypingNamesAndGetFilesToWatch(fs, logger, inferredTypings, filesToWatch, searchDir, "bower.json", "bower_components");
                addTypingNamesAndGetFilesToWatch(fs, logger, inferredTypings, filesToWatch, searchDir, "package.json", "node_modules");
            }
        }

        if (!typingsInfo.TypeAcquisition.DisableFilenameBasedTypeAcquisition.IsTrue())
        {
            getTypingNamesFromSourceFileNames(logger, inferredTypings, fileNames);
        }

        // add typings for unresolved imports
        var modules = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string module in (IEnumerable<string>?)typingsInfo.UnresolvedImports.Keys() ?? []) modules.Add(CoreUtil.NonRelativeModuleNameForTypingCache(module));
        addInferredTypings(logger, inferredTypings, modules, "Inferred typings from unresolved imports");

        // Remove typings that the user has added to the exclude list
        foreach (string excludeTypingName in typingsInfo.TypeAcquisition.Exclude ?? [])
        {
            inferredTypings.Remove(excludeTypingName);
            logger?.Log($"ATA:: Typing for {excludeTypingName} is in exclude list, will be ignored.");
        }

        // Add the cached typing locations for inferred typings that are already installed
        packageNameToTypingLocation.Range((name, typing) =>
        {
            if (inferredTypings.GetValueOrDefault(name).IsEmpty && typesRegistry.TryGetValue(name, out var registryEntry) && IsTypingUpToDate(typing, registryEntry))
            {
                inferredTypings[name] = typing.TypingsLocation;
            }
            return true;
        });

        var cachedTypingPaths = new List<RootedFilePath>();
        var newTypingNames = new List<string>();
        foreach (var (typing, inferred) in inferredTypings)
        {
            if (!inferred.IsEmpty) cachedTypingPaths.Add(inferred);
            else newTypingNames.Add(typing);
        }
        logger?.Log($"ATA:: Finished typings discovery: cachedTypingsPaths: {show(cachedTypingPaths)} newTypingNames: {show(newTypingNames)}, filesToWatch {show(filesToWatch)}");
        return (cachedTypingPaths, newTypingNames, filesToWatch);
    }

    /// <summary>As Go prints a slice.</summary>
    internal static string show<T>(IEnumerable<T> items) => "[" + string.Join(' ', items) + "]";

    private static void addInferredTypings(Logger? logger, Dictionary<string, RootedFilePath> inferredTypings, IEnumerable<string> typingNames, string message)
    {
        logger?.Log($"ATA:: {message}: {show(typingNames)}");
        foreach (string typingName in typingNames) inferredTypings.TryAdd(typingName, default);
    }

    /// <summary>
    /// Infer typing names from given file names. For example, the file name "jquery-min.2.3.4.js"
    /// should be inferred to the 'jquery' typing name; and "angular-route.1.2.3.js" should be inferred
    /// to the 'angular-route' typing name.
    /// </summary>
    /// <param name="fileNames">are the names for source files in the project</param>
    private static void getTypingNamesFromSourceFileNames(Logger? logger, Dictionary<string, RootedFilePath> inferredTypings, RootedFilePath[] fileNames)
    {
        bool hasJsxFile = false;
        var fromFileNames = new List<string>();
        foreach (RootedFilePath fileName in fileNames)
        {
            hasJsxFile = hasJsxFile || fileName.ExtensionIs(TsPathUtil.ExtensionJsx);
            string inferredTypingName = TsPathUtil.RemoveFileExtension(TsPathUtil.ToFileNameLowerCase(fileName.BaseName()));
            string cleanedTypingName = RemoveMinAndVersionNumbers(inferredTypingName);
            if (TypesMap.SafeFileNameToTypeName.TryGetValue(cleanedTypingName, out string? typeName)) fromFileNames.Add(typeName);
        }
        if (fromFileNames.Count > 0) addInferredTypings(logger, inferredTypings, fromFileNames, "Inferred typings from file names");
        if (hasJsxFile)
        {
            logger?.Log("ATA:: Inferred 'react' typings due to presence of '.jsx' extension");
            inferredTypings.TryAdd("react", default);
        }
    }

    /// <summary>Adds inferred typings from manifest/module pairs (think package.json + node_modules)</summary>
    /// <param name="projectRootPath">is the path to the directory where to look for package.json, bower.json and other typing information</param>
    /// <param name="manifestName">is the name of the manifest (package.json or bower.json)</param>
    /// <param name="modulesDirName">is the directory name for modules (node_modules or bower_components). Should be lowercase!</param>
    /// <param name="filesToWatch">are the files to watch for changes. We will push things into this array.</param>
    private static void addTypingNamesAndGetFilesToWatch(
        IFS fs, Logger? logger, Dictionary<string, RootedFilePath> inferredTypings, List<RootedPath> filesToWatch,
        RootedDirectoryPath projectRootPath, string manifestName, string modulesDirName)
    {
        // First, we check the manifests themselves. They're not
        // _required_, but they allow us to do some filtering when dealing
        // with big flat dep directories.
        RootedFilePath manifestPath = projectRootPath.ResolveFile(manifestName);
        var manifestTypingNames = new List<string>();
        (string manifestContents, bool ok) = fs.ReadFile(manifestPath);
        if (ok)
        {
            filesToWatch.Add(manifestPath.AsPath());
            (Fields manifest, Exception? err) = PackageJsonUtil.Parse(manifestContents);
            if (err is null)
            {
                foreach (Expected<Dictionary<string, string>> field in (ReadOnlySpan<Expected<Dictionary<string, string>>>)[manifest.Dependencies, manifest.DevDependencies, manifest.OptionalDependencies, manifest.PeerDependencies])
                {
                    if (field.Value is { } dependencies) manifestTypingNames.AddRange(dependencies.Keys);
                }
                addInferredTypings(logger, inferredTypings, manifestTypingNames, "Typing names in '" + manifestPath.AsString() + "' dependencies");
            }
        }

        // Now we scan the directories for typing information in
        // already-installed dependencies (if present). Note that this
        // step happens regardless of whether a manifest was present,
        // which is certainly a valid configuration, if an unusual one.
        RootedDirectoryPath packagesFolderPath = projectRootPath.ResolveDirectory(modulesDirName);
        filesToWatch.Add(packagesFolderPath.AsPath());
        if (!fs.DirectoryExists(packagesFolderPath)) return;

        // There's two cases we have to take into account here:
        // 1. If manifest is undefined, then we're not using a manifest.
        //    That means that we should scan _all_ dependencies at the top
        //    level of the modulesDir.
        // 2. If manifest is defined, then we can do some special
        //    filtering to reduce the amount of scanning we need to do.
        //
        // Previous versions of this algorithm checked for a `_requiredBy`
        // field in the package.json, but that field is only present in
        // `npm@>=3 <7`.

        // Package names that do **not** provide their own typings, so
        // we'll look them up.
        var packageNames = new List<string>();

        var dependencyManifestNames = new List<RootedFilePath>();
        if (manifestTypingNames.Count > 0)
        {
            // This is #1 described above.
            foreach (string typingName in manifestTypingNames)
            {
                dependencyManifestNames.Add(packagesFolderPath.ResolveFile(TsPathUtil.CombinePaths(typingName, manifestName)));
            }
        }
        else
        {
            // And #2. Depth = 3 because scoped packages look like `node_modules/@foo/bar/package.json`
            const int depth = 3;
            foreach (RootedFilePath dependencyManifest in VfsMatchUtil.ReadDirectory<string>(fs, packagesFolderPath, [TsPathUtil.ExtensionJson], [], [], depth))
            {
                if (dependencyManifest.BaseName() != manifestName) continue;

                // It's ok to treat
                // `node_modules/@foo/bar/package.json` as a manifest,
                // but not `node_modules/jquery/nested/package.json`.
                // We only assume depth 3 is ok for formally scoped
                // packages. So that needs this dance here.
                string[] pathComponents = dependencyManifest.Components();
                bool isScoped = pathComponents[^3].StartsWith('@');
                if (TsPathUtil.ToFileNameLowerCase(pathComponents[isScoped ? ^4 : ^3]) == modulesDirName) dependencyManifestNames.Add(dependencyManifest);
            }
        }

        logger?.Log($"ATA:: Searching for typing names in {packagesFolderPath}; all files: {show(dependencyManifestNames)}");

        // Once we have the names of things to look up, we iterate over
        // and either collect their included typings, or add them to the
        // list of typings we need to look up separately.
        foreach (RootedFilePath dependencyManifest in dependencyManifestNames)
        {
            (string contents, bool found) = fs.ReadFile(dependencyManifest);
            if (!found) continue;
            (Fields manifest, Exception? err) = PackageJsonUtil.Parse(contents);
            // If the package has its own d.ts typings, those will take precedence. Otherwise the package name will be used
            // to download d.ts files from DefinitelyTyped
            if (err is not null || string.IsNullOrEmpty(manifest.Name.Value)) continue;
            string? ownTypes = manifest.Types.Value;
            if (string.IsNullOrEmpty(ownTypes)) ownTypes = manifest.Typings.Value;
            if (!string.IsNullOrEmpty(ownTypes))
            {
                RootedFilePath absolutePath = dependencyManifest.Directory().ResolveFile(ownTypes);
                if (fs.FileExists(absolutePath))
                {
                    logger?.Log($"ATA::     Package '{manifest.Name.Value}' provides its own types.");
                    inferredTypings[manifest.Name.Value] = absolutePath;
                }
                else
                {
                    logger?.Log($"ATA::     Package '{manifest.Name.Value}' provides its own types but they are missing.");
                }
            }
            else
            {
                packageNames.Add(manifest.Name.Value);
            }
        }
        addInferredTypings(logger, inferredTypings, packageNames, "    Found package names");
    }

    /// <summary>Takes a string like "jquery-min.4.2.3" and returns "jquery"</summary>
    internal static string RemoveMinAndVersionNumbers(string fileName)
    {
        // We used to use the regex /[.-]((min)|(\d+(\.\d+)*))$/ and would just .replace it twice.
        // Unfortunately, that regex has O(n^2) performance because v8 doesn't match from the end of the string.
        // Instead, we now essentially scan the filename (backwards) ourselves.
        int end = fileName.Length;
        for (int pos = end; pos > 0;)
        {
            char ch = fileName[pos - 1];
            if (char.IsAsciiDigit(ch))
            {
                // Match a \d+ segment
                do
                {
                    pos--;
                    ch = pos > 0 ? fileName[pos - 1] : '\0';
                }
                while (char.IsAsciiDigit(ch));
            }
            else if (pos > 4 && ch is ('n' or 'N'))
            {
                // Looking for "min" or "min"
                // Already matched the 'n'
                pos--;
                if (fileName[pos - 1] is not ('i' or 'I')) break;
                pos--;
                if (fileName[pos - 1] is not ('m' or 'M')) break;
                pos--;
                ch = fileName[pos - 1];
            }
            else
            {
                // This character is not part of either suffix pattern
                break;
            }
            if (ch is not ('-' or '.')) break;
            pos--;
            end = pos;
        }
        return fileName[..end];
    }
}
