// Ported from TypeScript v7.1.2: tsc/internal/modulespecifiers/util.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using TsSharp.Ast;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.PackageJsonParsing;
using TsSharp.TsOptions;
using TsSharp.TsPath;

namespace TsSharp.ModuleSpecifiers;

/// <summary>Go: <c>modulespecifiers.NodeModulePathParts</c>.</summary>
public sealed class NodeModulePathParts
{
    public RootedDirectoryPath TopLevelNodeModulesSearchRoot;
    public RootedDirectoryPath TopLevelNodeModulesDirectory;
    public RootedDirectoryPath PackageRootDirectory;
    public string PackageName = "";
    public RelativePath PackageRelativePath;
    public bool HasNestedNodeModules;
    public bool IsDirectNodeModulesFile;

    public override string ToString() =>
        $"{{TopLevelNodeModulesSearchRoot:{TopLevelNodeModulesSearchRoot} TopLevelNodeModulesDirectory:{TopLevelNodeModulesDirectory} " +
        $"PackageRootDirectory:{PackageRootDirectory} PackageName:{PackageName} PackageRelativePath:{PackageRelativePath} " +
        $"HasNestedNodeModules:{(HasNestedNodeModules ? "true" : "false")} IsDirectNodeModulesFile:{(IsDirectNodeModulesFile ? "true" : "false")}}}";
}

/// <summary>Go: <c>modulespecifiers.nodeModulesPathParseState</c>.</summary>
internal enum NodeModulesPathParseState : byte
{
    BeforeNodeModules = 0,
    NodeModules = 1,
    Scope = 2,
    PackageContent = 3,
}

public static partial class ModuleSpecifiersUtil
{
    /// <summary>Go: <c>modulespecifiers.regexPatternCacheKey</c>.</summary>
    private readonly record struct RegexPatternCacheKey(string Pattern, bool CaseInsensitive);

    // Go: regexPatternCacheMu (sync.RWMutex) + regexPatternCache.
    private static readonly ReaderWriterLockSlim s_regexPatternCacheMu = new();
    private static readonly Dictionary<RegexPatternCacheKey, Regex?> s_regexPatternCache = new();

    /// <summary>Go: <c>modulespecifiers.comparePathsByRedirect</c>.</summary>
    internal static int ComparePathsByRedirect(ModulePath a, ModulePath b, CaseSensitivity caseSensitivity)
    {
        // Redirects sort first, matching Strada's compareBooleans(b.isRedirect, a.isRedirect).
        int c = CoreUtil.CompareBooleans(b.IsRedirect, a.IsRedirect);
        if (c != 0)
        {
            return c;
        }
        c = a.FileName.DirectorySeparatorCount().CompareTo(b.FileName.DirectorySeparatorCount());
        if (c != 0)
        {
            return c;
        }
        // Strada relies on Map insertion order to break remaining ties deterministically;
        // Go maps are unordered, so compare paths to keep the ordering stable.
        return caseSensitivity.CompareFilePaths(a.FileName, b.FileName);
    }

    /// <summary>Go: <c>modulespecifiers.PathIsBareSpecifier</c>.</summary>
    public static bool PathIsBareSpecifier(ModuleSpecifier path) => !path.IsAbsolute() && !path.IsRelative();

    /// <summary>Go: <c>modulespecifiers.IsExcludedByRegex</c>.</summary>
    public static bool IsExcludedByRegex(string moduleSpecifier, string[]? excludes)
    {
        foreach (string pattern in excludes.AsSpan())
        {
            Regex? re = StringToRegex(pattern);
            if (re is null)
            {
                continue;
            }
            if (re.IsMatch(moduleSpecifier))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Go: <c>modulespecifiers.stringToRegex</c>.</summary>
    /// <remarks>
    /// DIVERGENCE: Go compiles the pattern with RE2 (package regexp). Here it is compiled by .NET with
    /// RegexOptions.NonBacktracking, which, like RE2, rejects lookarounds, backreferences and atomic groups (the
    /// pattern then counts as invalid, as in Go) and matches in linear time. Remaining differences are in syntax RE2
    /// does not share with .NET (e.g. .NET's \d and \w are Unicode-aware, RE2's are ASCII; .NET's $ also matches
    /// before a final newline).
    /// </remarks>
    internal static Regex? StringToRegex(string pattern)
    {
        bool caseInsensitive = false;

        if (pattern.Length > 2 && pattern[0] == '/')
        {
            int lastSlash = pattern.LastIndexOf('/');
            if (lastSlash > 0)
            {
                bool hasUnescapedMiddleSlash = false;
                for (int i = 1; i < lastSlash; i++)
                {
                    if (pattern[i] == '/' && (i == 0 || pattern[i - 1] != '\\'))
                    {
                        hasUnescapedMiddleSlash = true;
                        break;
                    }
                }

                if (!hasUnescapedMiddleSlash)
                {
                    string flags = pattern[(lastSlash + 1)..];
                    pattern = pattern[1..lastSlash];

                    foreach (char flag in flags)
                    {
                        switch (flag)
                        {
                            case 'i':
                                caseInsensitive = true;
                                break;
                        }
                    }
                }
            }
        }
        var key = new RegexPatternCacheKey(pattern, caseInsensitive);

        Regex? re;
        bool ok;
        s_regexPatternCacheMu.EnterReadLock();
        try
        {
            ok = s_regexPatternCache.TryGetValue(key, out re);
        }
        finally
        {
            s_regexPatternCacheMu.ExitReadLock();
        }
        if (ok)
        {
            return re;
        }

        s_regexPatternCacheMu.EnterWriteLock();
        try
        {
            if (s_regexPatternCache.TryGetValue(key, out re))
            {
                return re;
            }

            if (s_regexPatternCache.Count > 1000)
            {
                s_regexPatternCache.Clear();
            }

            string compilePattern = pattern;
            if (caseInsensitive)
            {
                compilePattern = "(?i:" + pattern + ")";
            }

            Regex compiled;
            try
            {
                compiled = new Regex(compilePattern, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException)
            {
                s_regexPatternCache[key] = null;
                return null;
            }
            s_regexPatternCache[key] = compiled;
            return compiled;
        }
        finally
        {
            s_regexPatternCacheMu.ExitWriteLock();
        }
    }

    /// <summary>Go: <c>modulespecifiers.GetJSExtensionForDeclarationFileExtension</c>.</summary>
    public static string GetJSExtensionForDeclarationFileExtension(string ext) => ext switch
    {
        TsPathUtil.ExtensionDts => TsPathUtil.ExtensionJs,
        TsPathUtil.ExtensionDmts => TsPathUtil.ExtensionMjs,
        TsPathUtil.ExtensionDcts => TsPathUtil.ExtensionCjs,
        // .d.json.ts and the like
        _ => ext[".d".Length..(ext.Length - TsPathUtil.ExtensionTs.Length)],
    };

    /// <summary>
    /// Go: <c>modulespecifiers.TryGetRealFileNameForNonJSDeclarationFileName</c> — remaps files like `foo.d.json.ts` or
    /// `foo.module.d.css.ts` back to their real non-JS names.
    /// </summary>
    public static string TryGetRealFileNameForNonJSDeclarationFileName(string fileName)
    {
        string baseName = TsPathUtil.GetBaseFileName(fileName);
        // Ends with .ts, contains ".d.", and is NOT a standard .d.ts file
        if (!fileName.EndsWith(TsPathUtil.ExtensionTs, StringComparison.Ordinal) ||
            !baseName.Contains(".d.", StringComparison.Ordinal) ||
            baseName.EndsWith(TsPathUtil.ExtensionDts, StringComparison.Ordinal))
        {
            return "";
        }
        string noExtension = TsPathUtil.RemoveExtension(fileName, TsPathUtil.ExtensionTs);
        int lastDotIndex = noExtension.LastIndexOf('.');
        string ext = noExtension[lastDotIndex..];
        (string before, _, _) = Cut(noExtension, ".d.");
        return before + ext;
    }

    /// <summary>Go: <c>modulespecifiers.getJSExtensionForFile</c>.</summary>
    internal static string GetJSExtensionForFile(string fileName, CompilerOptions options)
    {
        string result = ModuleUtil.TryGetJSExtensionForFile(fileName, options);
        if (result.Length == 0)
        {
            throw new InvalidOperationException($"Extension {ExtensionFromPath(fileName)} is unsupported:: FileName:: {fileName}");
        }
        return result;
    }

    /// <summary>Go: <c>modulespecifiers.getJSExtensionForFileName</c>.</summary>
    internal static string GetJSExtensionForFileName(RootedFilePath fileName, CompilerOptions options)
    {
        string result = ModuleUtil.TryGetJSExtensionForFileName(fileName, options);
        if (result.Length == 0)
        {
            throw new InvalidOperationException($"Extension {fileName.Extension()} is unsupported:: FileName:: {fileName}");
        }
        return result;
    }

    /// <summary>Go: <c>modulespecifiers.extensionFromPath</c> — gets the extension from a path. Path must have a valid extension.</summary>
    internal static string ExtensionFromPath(string path)
    {
        string ext = TsPathUtil.TryGetExtensionFromPath(path);
        if (ext.Length == 0)
        {
            throw new InvalidOperationException($"File {path} has unknown extension.");
        }
        return ext;
    }

    /// <summary>Go: <c>modulespecifiers.tryGetAnyFileFromPath</c>.</summary>
    internal static bool TryGetAnyFileFromPath(ModuleSpecifierGenerationHost host, RootedFilePath path)
    {
        // !!! TODO: shouldn't this use readdir instead of fileexists for perf?
        // We check all js, `node` and `json` extensions in addition to TS, since node module resolution would also choose those over the directory
        string[][] extGroups = TsOptionsUtil.GetSupportedExtensions(
            new CompilerOptions
            {
                AllowJs = Tristate.TSTrue,
            },
            [".node", ".json"]);
        foreach (string[] exts in extGroups)
        {
            foreach (string e in exts)
            {
                if (host.FileExists(path.AppendSuffix(e)))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>Go: <c>modulespecifiers.getPathsRelativeToRootDirs</c>.</summary>
    internal static List<RelativePath>? GetPathsRelativeToRootDirs(RootedFilePath path, RootedDirectoryPath[]? rootDirs, CaseSensitivity caseSensitivity)
    {
        List<RelativePath>? results = null;
        foreach (RootedDirectoryPath rootDir in rootDirs.AsSpan())
        {
            RelativePath relativePath = GetRelativePathIfInSameVolume(path, rootDir, caseSensitivity);
            if (!IsPathRelativeToParent(relativePath))
            {
                results ??= new List<RelativePath>();
                results.Add(relativePath);
            }
        }
        return results;
    }

    /// <summary>Go: <c>modulespecifiers.isPathRelativeToParent</c>.</summary>
    internal static bool IsPathRelativeToParent(RelativePath path) => path.IsParentRelative();

    /// <summary>Go: <c>modulespecifiers.getRelativePathIfInSameVolume</c>.</summary>
    internal static RelativePath GetRelativePathIfInSameVolume(RootedFilePath path, RootedDirectoryPath directoryPath, CaseSensitivity caseSensitivity)
    {
        (RelativePath relativePath, bool ok) = caseSensitivity.RelativePathFromDirectory(directoryPath, path);
        if (!ok)
        {
            return default;
        }
        return relativePath;
    }

    /// <summary>Go: <c>modulespecifiers.resolvePathPatternIfInSameVolume</c>.</summary>
    internal static string ResolvePathPatternIfInSameVolume(string path, RootedDirectoryPath directoryPath, CaseSensitivity caseSensitivity)
    {
        string relativePath = TsPathUtil.ResolveRelativePathToDirectoryOrUrl(
            directoryPath.AsString(),
            path,
            false,
            directoryPath,
            caseSensitivity);

        if (TsPathUtil.IsRootedDiskPath(relativePath))
        {
            return "";
        }
        return relativePath;
    }

    /// <summary>Go: <c>modulespecifiers.packageJsonPathsAreEqual</c>.</summary>
    internal static bool PackageJsonPathsAreEqual(RootedDirectoryPath a, RootedDirectoryPath b, CaseSensitivity caseSensitivity)
    {
        if (a == b)
        {
            return true;
        }
        if (a.IsEmpty || b.IsEmpty)
        {
            return false;
        }
        return caseSensitivity.ComparePaths(a.AsPath(), b.AsPath()) == 0;
    }

    /// <summary>Go: <c>modulespecifiers.prefersTsExtension</c>.</summary>
    internal static bool PrefersTsExtension(ModuleSpecifierEnding[] allowedEndings)
    {
        int jsPriority = Array.IndexOf(allowedEndings, ModuleSpecifierEnding.JsExtension);
        int tsPriority = Array.IndexOf(allowedEndings, ModuleSpecifierEnding.TsExtension);
        if (tsPriority > -1)
        {
            return tsPriority < jsPriority;
        }
        return false;
    }

    /// <summary>Go: <c>modulespecifiers.replaceFirstStar</c> (<c>strings.Replace(s, "*", replacement, 1)</c>).</summary>
    internal static string ReplaceFirstStar(string s, string replacement)
    {
        int i = s.IndexOf('*');
        if (i < 0)
        {
            return s;
        }
        return string.Concat(s.AsSpan(0, i), replacement, s.AsSpan(i + 1));
    }

    /// <summary>Go: <c>modulespecifiers.GetNodeModulePathParts</c>.</summary>
    public static NodeModulePathParts? GetNodeModulePathParts(RootedFilePath fileName)
    {
        string fullPath = fileName.AsString();
        int topLevelNodeModulesIndex = -1;
        int packageNameStart = -1;
        int packageRootIndex = -1;
        bool hasNestedNodeModules = false;
        int partEnd = 0;
        NodeModulesPathParseState state = NodeModulesPathParseState.BeforeNodeModules;

        while (partEnd >= 0)
        {
            int partStart = partEnd;
            partEnd = CoreUtil.IndexAfter(fullPath, "/", partStart + 1);
            switch (state)
            {
                case NodeModulesPathParseState.BeforeNodeModules:
                    if (fullPath.AsSpan(partStart).StartsWith("/node_modules/", StringComparison.Ordinal))
                    {
                        topLevelNodeModulesIndex = partStart;
                        state = NodeModulesPathParseState.NodeModules;
                    }
                    break;
                case NodeModulesPathParseState.NodeModules:
                    packageNameStart = partStart + 1;
                    if (packageNameStart >= fullPath.Length)
                    {
                        return null;
                    }
                    if (fullPath[packageNameStart] == '@')
                    {
                        state = NodeModulesPathParseState.Scope;
                    }
                    else
                    {
                        packageRootIndex = partEnd;
                        state = NodeModulesPathParseState.PackageContent;
                    }
                    break;
                case NodeModulesPathParseState.Scope:
                    packageRootIndex = partEnd;
                    state = NodeModulesPathParseState.PackageContent;
                    break;
                case NodeModulesPathParseState.PackageContent:
                    if (fullPath.AsSpan(partStart).StartsWith("/node_modules/", StringComparison.Ordinal))
                    {
                        hasNestedNodeModules = true;
                        state = NodeModulesPathParseState.NodeModules;
                    }
                    break;
            }
        }

        if (topLevelNodeModulesIndex == -1 || packageNameStart == -1)
        {
            return null;
        }

        int rootLength = fileName.RootLength();
        int searchRootEnd = Math.Max(topLevelNodeModulesIndex, rootLength);
        RootedDirectoryPath topLevelNodeModulesSearchRoot = TsPathUtil.RootedDirectoryPathFromNormalized(fullPath[..searchRootEnd]);
        RootedDirectoryPath topLevelNodeModulesDirectory = TsPathUtil.RootedDirectoryPathFromNormalized(
            fullPath[..(topLevelNodeModulesIndex + "/node_modules".Length)]);
        if (packageRootIndex == -1)
        {
            return new NodeModulePathParts
            {
                TopLevelNodeModulesSearchRoot = topLevelNodeModulesSearchRoot,
                TopLevelNodeModulesDirectory = topLevelNodeModulesDirectory,
                PackageName = fullPath[packageNameStart..],
                HasNestedNodeModules = hasNestedNodeModules,
                IsDirectNodeModulesFile = true,
            };
        }
        RootedDirectoryPath packageRootDirectory = TsPathUtil.RootedDirectoryPathFromNormalized(fullPath[..packageRootIndex]);
        return new NodeModulePathParts
        {
            TopLevelNodeModulesSearchRoot = topLevelNodeModulesSearchRoot,
            TopLevelNodeModulesDirectory = topLevelNodeModulesDirectory,
            PackageRootDirectory = packageRootDirectory,
            PackageName = fullPath[packageNameStart..packageRootIndex],
            PackageRelativePath = TsPathUtil.RelativePathFromNormalized(fullPath[(packageRootIndex + 1)..]),
            HasNestedNodeModules = hasNestedNodeModules,
        };
    }

    /// <summary>Go: <c>modulespecifiers.GetNodeModulesPackageName</c>.</summary>
    public static ModuleSpecifier GetNodeModulesPackageName(
        CompilerOptions compilerOptions,
        SourceFile importingSourceFile, // !!! | FutureSourceFile
        RootedFilePath nodeModulesFileName,
        ModuleSpecifierGenerationHost host,
        UserPreferences preferences,
        ModuleSpecifierOptions options)
    {
        Info info = GetInfo(importingSourceFile.FileName(), host);
        List<ModulePath> modulePaths = GetAllModulePaths(info, nodeModulesFileName, host, compilerOptions, preferences, options);
        foreach (ModulePath modulePath in modulePaths)
        {
            ModuleSpecifier result = TryGetModuleNameAsNodeModule(modulePath, info, importingSourceFile, host, compilerOptions, preferences, true /*packageNameOnly*/, options.OverrideImportMode);
            if (result.AsString().Length > 0)
            {
                return result;
            }
        }
        return default;
    }

    /// <summary>Go: <c>modulespecifiers.allKeysStartWithDot</c>.</summary>
    internal static bool AllKeysStartWithDot(OrderedMap<string, ExportsOrImports>? obj)
    {
        foreach (string k in obj.Keys())
        {
            if (!k.StartsWith('.'))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Go: <c>modulespecifiers.GetPackageNameFromDirectory</c>.</summary>
    public static string GetPackageNameFromDirectory(RootedPath path)
    {
        string fileOrDirectoryPath = path.AsString();
        int last = fileOrDirectoryPath.LastIndexOf("/node_modules/", StringComparison.Ordinal);
        if (last < 0)
        {
            return "";
        }
        string basename = fileOrDirectoryPath[(last + "/node_modules/".Length)..];

        if (basename[0] == '.')
        {
            return "";
        }

        int nextSlash = basename.IndexOf('/');
        if (nextSlash == -1)
        {
            return basename;
        }

        if (basename[0] != '@' || nextSlash == basename.Length - 1)
        {
            return basename[..nextSlash];
        }

        int secondSlash = basename.AsSpan(nextSlash + 1).IndexOf('/');
        if (secondSlash == -1)
        {
            return basename;
        }

        return basename[..(nextSlash + 1 + secondSlash)];
    }

    /// <summary>
    /// Go: <c>modulespecifiers.ProcessEntrypointEnding</c> — processes a pre-computed module specifier from a package.json
    /// exports entrypoint according to the entrypoint's Ending type and the user's preferred endings.
    /// </summary>
    public static ModuleSpecifier ProcessEntrypointEnding(
        ResolvedEntrypoint entrypoint,
        UserPreferences prefs,
        ModuleSpecifierGenerationHost host,
        CompilerOptions options,
        SourceFileForSpecifierGeneration importingSourceFile,
        ModuleSpecifierEnding[]? allowedEndings)
    {
        string specifier = entrypoint.ModuleSpecifier.AsString();
        if (entrypoint.Ending == Ending.Fixed)
        {
            return entrypoint.ModuleSpecifier;
        }

        if (allowedEndings is null || allowedEndings.Length == 0)
        {
            allowedEndings = GetAllowedEndingsInPreferredOrder(
                prefs,
                host,
                options,
                importingSourceFile,
                "",
                host.GetDefaultResolutionModeForFile(importingSourceFile));
        }

        ModuleSpecifierEnding preferredEnding = allowedEndings[0];

        // Handle declaration file extensions
        string dtsExtension = TsPathUtil.GetDeclarationFileExtension(specifier);
        if (dtsExtension != "")
        {
            switch (preferredEnding)
            {
                case ModuleSpecifierEnding.TsExtension:
                case ModuleSpecifierEnding.JsExtension:
                {
                    // Map .d.ts -> .js, .d.mts -> .mjs, .d.cts -> .cjs
                    string jsExtension = GetJSExtensionForDeclarationFileExtension(dtsExtension);
                    return TsPathUtil.ToModuleSpecifier(TsPathUtil.ChangeAnyExtension(specifier, jsExtension, [dtsExtension], CaseSensitivity.CaseSensitive));
                }
                case ModuleSpecifierEnding.Minimal:
                case ModuleSpecifierEnding.Index:
                {
                    if (entrypoint.Ending == Ending.Changeable)
                    {
                        // .d.mts/.d.cts must keep an extension; rewrite to .mjs/.cjs instead of dropping
                        if (dtsExtension == TsPathUtil.ExtensionDts)
                        {
                            specifier = TsPathUtil.RemoveExtension(specifier, dtsExtension);
                            if (preferredEnding == ModuleSpecifierEnding.Minimal)
                            {
                                specifier = TrimSuffix(specifier, "/index");
                            }
                            return TsPathUtil.ToModuleSpecifier(specifier);
                        }
                        string changeableJsExtension = GetJSExtensionForDeclarationFileExtension(dtsExtension);
                        return TsPathUtil.ToModuleSpecifier(TsPathUtil.ChangeAnyExtension(specifier, changeableJsExtension, [dtsExtension], CaseSensitivity.CaseSensitive));
                    }
                    // EndingExtensionChangeable - can only change extension, not remove it
                    string jsExtension = GetJSExtensionForDeclarationFileExtension(dtsExtension);
                    return TsPathUtil.ToModuleSpecifier(TsPathUtil.ChangeAnyExtension(specifier, jsExtension, [dtsExtension], CaseSensitivity.CaseSensitive));
                }
            }
            return TsPathUtil.ToModuleSpecifier(specifier);
        }

        // Handle .ts/.tsx/.mts/.cts extensions
        if (TsPathUtil.FileExtensionIsOneOf(specifier, [TsPathUtil.ExtensionTs, TsPathUtil.ExtensionTsx, TsPathUtil.ExtensionMts, TsPathUtil.ExtensionCts]))
        {
            switch (preferredEnding)
            {
                case ModuleSpecifierEnding.TsExtension:
                    return TsPathUtil.ToModuleSpecifier(specifier);
                case ModuleSpecifierEnding.JsExtension:
                {
                    string jsExtension = ModuleUtil.TryGetJSExtensionForFile(specifier, options);
                    if (jsExtension != "")
                    {
                        return TsPathUtil.ToModuleSpecifier(TsPathUtil.RemoveFileExtension(specifier) + jsExtension);
                    }
                    return TsPathUtil.ToModuleSpecifier(specifier);
                }
                case ModuleSpecifierEnding.Minimal:
                case ModuleSpecifierEnding.Index:
                {
                    if (entrypoint.Ending == Ending.Changeable)
                    {
                        specifier = TsPathUtil.RemoveFileExtension(specifier);
                        if (preferredEnding == ModuleSpecifierEnding.Minimal)
                        {
                            specifier = TrimSuffix(specifier, "/index");
                        }
                        return TsPathUtil.ToModuleSpecifier(specifier);
                    }
                    // EndingExtensionChangeable - can only change extension, not remove it
                    string jsExtension = ModuleUtil.TryGetJSExtensionForFile(specifier, options);
                    if (jsExtension != "")
                    {
                        return TsPathUtil.ToModuleSpecifier(TsPathUtil.RemoveFileExtension(specifier) + jsExtension);
                    }
                    return TsPathUtil.ToModuleSpecifier(specifier);
                }
            }
            return TsPathUtil.ToModuleSpecifier(specifier);
        }

        // Handle .js/.jsx/.mjs/.cjs extensions
        if (TsPathUtil.FileExtensionIsOneOf(specifier, [TsPathUtil.ExtensionJs, TsPathUtil.ExtensionJsx, TsPathUtil.ExtensionMjs, TsPathUtil.ExtensionCjs]))
        {
            switch (preferredEnding)
            {
                case ModuleSpecifierEnding.TsExtension:
                case ModuleSpecifierEnding.JsExtension:
                    return TsPathUtil.ToModuleSpecifier(specifier);
                case ModuleSpecifierEnding.Minimal:
                case ModuleSpecifierEnding.Index:
                    if (entrypoint.Ending == Ending.Changeable)
                    {
                        specifier = TsPathUtil.RemoveFileExtension(specifier);
                        if (preferredEnding == ModuleSpecifierEnding.Minimal)
                        {
                            specifier = TrimSuffix(specifier, "/index");
                        }
                        return TsPathUtil.ToModuleSpecifier(specifier);
                    }
                    // EndingExtensionChangeable - keep the extension
                    return TsPathUtil.ToModuleSpecifier(specifier);
            }
            return TsPathUtil.ToModuleSpecifier(specifier);
        }

        // For other extensions (like .json), return as-is
        return TsPathUtil.ToModuleSpecifier(specifier);
    }

    /// <summary>Go: <c>strings.TrimSuffix</c>.</summary>
    private static string TrimSuffix(string s, string suffix) =>
        s.EndsWith(suffix, StringComparison.Ordinal) ? s[..^suffix.Length] : s;

    /// <summary>Go: <c>strings.Cut</c>.</summary>
    private static (string before, string after, bool found) Cut(string s, string sep)
    {
        int i = s.IndexOf(sep, StringComparison.Ordinal);
        if (i >= 0)
        {
            return (s[..i], s[(i + sep.Length)..], true);
        }
        return (s, "", false);
    }
}
