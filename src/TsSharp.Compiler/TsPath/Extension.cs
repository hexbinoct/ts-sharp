// Ported from TypeScript v7.1.2: tsc/internal/tspath/extension.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;

namespace TsSharp.TsPath;

public static partial class TsPathUtil
{
    public const string ExtensionTs = ".ts";
    public const string ExtensionTsx = ".tsx";
    public const string ExtensionDts = ".d.ts";
    public const string ExtensionJs = ".js";
    public const string ExtensionJsx = ".jsx";
    public const string ExtensionJson = ".json";
    public const string ExtensionTsBuildInfo = ".tsbuildinfo";
    public const string ExtensionMjs = ".mjs";
    public const string ExtensionMts = ".mts";
    public const string ExtensionDmts = ".d.mts";
    public const string ExtensionCjs = ".cjs";
    public const string ExtensionCts = ".cts";
    public const string ExtensionDcts = ".d.cts";

    // These are Go package-level slices (mutable in principle, never mutated). Do not write to them.
    public static readonly string[] SupportedDeclarationExtensions = [ExtensionDts, ExtensionDcts, ExtensionDmts];
    public static readonly string[] SupportedTSImplementationExtensions = [ExtensionTs, ExtensionTsx, ExtensionMts, ExtensionCts];
    internal static readonly string[] SupportedTSExtensionsForExtractExtension = [ExtensionDts, ExtensionDcts, ExtensionDmts, ExtensionTs, ExtensionTsx, ExtensionMts, ExtensionCts];
    public static readonly string[][] AllSupportedExtensions = [[ExtensionTs, ExtensionTsx, ExtensionDts, ExtensionJs, ExtensionJsx], [ExtensionCts, ExtensionDcts, ExtensionCjs], [ExtensionMts, ExtensionDmts, ExtensionMjs]];
    public static readonly string[][] SupportedTSExtensions = [[ExtensionTs, ExtensionTsx, ExtensionDts], [ExtensionCts, ExtensionDcts], [ExtensionMts, ExtensionDmts]];
    public static readonly string[] SupportedTSExtensionsFlat = [ExtensionTs, ExtensionTsx, ExtensionDts, ExtensionCts, ExtensionDcts, ExtensionMts, ExtensionDmts];
    public static readonly string[][] SupportedJSExtensions = [[ExtensionJs, ExtensionJsx], [ExtensionMjs], [ExtensionCjs]];
    public static readonly string[] SupportedJSExtensionsFlat = [ExtensionJs, ExtensionJsx, ExtensionMjs, ExtensionCjs];
    public static readonly string[][] AllSupportedExtensionsWithJson = [.. AllSupportedExtensions, [ExtensionJson]];
    public static readonly string[][] SupportedTSExtensionsWithJson = [.. SupportedTSExtensions, [ExtensionJson]];
    public static readonly string[] SupportedTSExtensionsWithJsonFlat = [.. SupportedTSExtensionsFlat, ExtensionJson];
    public static readonly string[] ExtensionsNotSupportingExtensionlessResolution = [ExtensionMts, ExtensionDmts, ExtensionMjs, ExtensionCts, ExtensionDcts, ExtensionCjs];

    public static bool ExtensionIsTs(string ext) =>
        ext == ExtensionTs || ext == ExtensionTsx || ext == ExtensionDts || ext == ExtensionMts || ext == ExtensionDmts || ext == ExtensionCts || ext == ExtensionDcts ||
        ext.Length >= 7 && ext.StartsWith(".d.", StringComparison.Ordinal) && ext.EndsWith(".ts", StringComparison.Ordinal);

    internal static readonly string[] ExtensionsToRemove = [ExtensionDts, ExtensionDmts, ExtensionDcts, ExtensionMjs, ExtensionMts, ExtensionCjs, ExtensionCts, ExtensionTs, ExtensionJs, ExtensionTsx, ExtensionJsx, ExtensionJson];

    public static string RemoveFileExtension(string path)
    {
        // Remove any known extension even if it has more than one dot
        foreach (string ext in ExtensionsToRemove)
        {
            if (path.EndsWith(ext, StringComparison.Ordinal))
            {
                return path[..^ext.Length];
            }
        }

        return path;
    }

    public static string RemoveAnyFileExtension(string path)
    {
        string withoutExtension = RemoveFileExtension(path);
        if (withoutExtension != path)
        {
            return withoutExtension;
        }
        string extension = GetAnyExtensionFromPath(path, default, CaseSensitivity.CaseSensitive);
        if (extension != "")
        {
            return RemoveExtension(path, extension);
        }
        return path;
    }

    public static string TryGetExtensionFromPath(string p)
    {
        foreach (string ext in ExtensionsToRemove)
        {
            if (FileExtensionIs(p, ext))
            {
                return ext;
            }
        }
        return "";
    }

    public static string RemoveExtension(string path, string extension) => path[..^extension.Length];

    public static bool FileExtensionIsOneOf(string path, ReadOnlySpan<string> extensions)
    {
        foreach (string ext in extensions)
        {
            if (FileExtensionIs(path, ext))
            {
                return true;
            }
        }
        return false;
    }

    public static string TryExtractTSExtension(string fileName)
    {
        foreach (string ext in SupportedTSExtensionsForExtractExtension)
        {
            if (FileExtensionIs(fileName, ext))
            {
                return ext;
            }
        }
        return "";
    }

    public static bool HasTSFileExtension(string path) => FileExtensionIsOneOf(path, SupportedTSExtensionsFlat);

    public static bool HasImplementationTSFileExtension(string path) =>
        FileExtensionIsOneOf(path, SupportedTSImplementationExtensions) && !IsDeclarationFileName(path);

    public static bool HasJSFileExtension(string path) => FileExtensionIsOneOf(path, SupportedJSExtensionsFlat);

    public static bool HasJSONFileExtension(string path) => FileExtensionIs(path, ExtensionJson);

    public static bool IsDeclarationFileName(string fileName) => GetDeclarationFileExtension(fileName) != "";

    public static bool ExtensionIsOneOf(string ext, ReadOnlySpan<string> extensions) => extensions.Contains(ext);

    public static string GetDeclarationFileExtension(string fileName) =>
        GetDeclarationFileExtensionFromNormalized(NormalizeSlashes(fileName));

    internal static string GetDeclarationFileExtensionFromNormalized(string fileName)
    {
        string @base = GetBaseFileNameFromNormalized(fileName);
        foreach (string ext in SupportedDeclarationExtensions)
        {
            if (@base.EndsWith(ext, StringComparison.Ordinal))
            {
                return ext;
            }
        }
        if (@base.EndsWith(ExtensionTs, StringComparison.Ordinal))
        {
            int index = @base.IndexOf(".d.", StringComparison.Ordinal);
            if (index >= 0)
            {
                return @base[index..];
            }
        }
        return "";
    }

    public static string GetDeclarationEmitExtensionForPath(string path)
    {
        if (FileExtensionIsOneOf(path, [ExtensionMjs, ExtensionMts]))
        {
            return ExtensionDmts;
        }
        if (FileExtensionIsOneOf(path, [ExtensionCjs, ExtensionCts]))
        {
            return ExtensionDcts;
        }
        if (FileExtensionIsOneOf(path, [ExtensionTs, ExtensionTsx, ExtensionJs, ExtensionJsx]))
        {
            return ExtensionDts;
        }
        string ext = GetAnyExtensionFromPath(path, default, CaseSensitivity.CaseSensitive);
        if (ext != "")
        {
            return ".d" + ext + ".ts";
        }
        return ExtensionDts;
    }

    /// <summary>
    /// ChangeAnyExtension changes the extension of a path to the provided extension if it has one of the provided extensions.
    /// <code>
    /// ChangeAnyExtension("/path/to/file.ext", ".js", ".ext") === "/path/to/file.js"
    /// ChangeAnyExtension("/path/to/file.ext", ".js", ".ts") === "/path/to/file.ext"
    /// ChangeAnyExtension("/path/to/file.ext", ".js", [".ext", ".ts"]) === "/path/to/file.js"
    /// </code>
    /// </summary>
    public static string ChangeAnyExtension(string path, string ext, ReadOnlySpan<string> extensions, CaseSensitivity caseSensitivity)
    {
        string pathext = GetAnyExtensionFromPath(path, extensions, caseSensitivity);
        if (pathext != "")
        {
            string result = path[..^pathext.Length];
            if (ext == "")
            {
                return result;
            }
            if (ext.StartsWith('.'))
            {
                return result + ext;
            }
            return result + "." + ext;
        }
        return path;
    }

    public static string ChangeExtension(string path, string newExtension) =>
        ChangeAnyExtension(path, newExtension, ExtensionsToRemove, CaseSensitivity.CaseSensitive);

    /// <summary>
    /// Like `changeAnyExtension`, but declaration file extensions are recognized
    /// and replaced starting from the `.d`.
    /// <code>
    /// changeAnyExtension("file.d.ts", ".js") === "file.d.js"
    /// changeFullExtension("file.d.ts", ".js") === "file.js"
    /// </code>
    /// </summary>
    public static string ChangeFullExtension(string path, string newExtension)
    {
        string declarationExtension = GetDeclarationFileExtension(path);
        if (declarationExtension != "")
        {
            string ext = newExtension;
            if (ext == "")
            {
                return path[..^declarationExtension.Length];
            }
            if (!ext.StartsWith('.'))
            {
                ext = "." + ext;
            }
            return path[..^declarationExtension.Length] + ext;
        }
        return ChangeExtension(path, newExtension);
    }

    public static string[] GetPossibleOriginalInputExtensionForExtension(string path)
    {
        if (FileExtensionIsOneOf(path, [ExtensionDmts, ExtensionMjs, ExtensionMts]))
        {
            return [ExtensionMts, ExtensionMjs];
        }
        if (FileExtensionIsOneOf(path, [ExtensionDcts, ExtensionCjs, ExtensionCts]))
        {
            return [ExtensionCts, ExtensionCjs];
        }
        // Handle any custom .d.x.ts extension (e.g., .d.json.ts -> .json, .d.css.ts -> .css)
        string ext = GetDeclarationFileExtension(path);
        if (ext != "" && ext != ExtensionDts)
        {
            string inner = ext[".d.".Length..^".ts".Length];
            return ["." + inner];
        }
        return [ExtensionTsx, ExtensionTs, ExtensionJsx, ExtensionJs];
    }
}
