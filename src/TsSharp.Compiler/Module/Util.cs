// Ported from TypeScript v7.1.2: tsc/internal/module/util.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;
using TsSharp.Semver;
using TsSharp.TsPath;
using SemverVersion = TsSharp.Semver.Version;

namespace TsSharp.Module;

public static partial class ModuleUtil
{
    private static readonly SemverVersion TypeScriptVersion = SemverUtil.MustParse(CoreUtil.Version());

    public const string InferredTypesContainingFile = "__inferred type names__.ts";

    public static bool IsApplicableVersionedTypesKey(string key)
    {
        if (!key.StartsWith("types@", StringComparison.Ordinal)) return false;
        (VersionRange range, bool ok) = SemverUtil.TryParseVersionRange(key["types@".Length..]);
        if (!ok) return false;
        SemverVersion version = TypeScriptVersion;
        return range.Test(in version);
    }

    public static RootedDirectoryPath NodeModulePackageRootForFile(RootedFilePath resolved) =>
        ParseNodeModulePackageRoot(resolved.AsString(), isDirectory: false);

    public static RootedDirectoryPath NodeModulePackageRootForDirectory(RootedDirectoryPath resolved) =>
        ParseNodeModulePackageRoot(resolved.AsString(), isDirectory: true);

    private static RootedDirectoryPath ParseNodeModulePackageRoot(string path, bool isDirectory)
    {
        int idx = path.LastIndexOf("/node_modules/", StringComparison.Ordinal);
        if (idx == -1) return default;

        int indexAfterNodeModules = idx + "/node_modules/".Length;
        int indexAfterPackageName = MoveToNextDirectorySeparatorIfAvailable(path, indexAfterNodeModules, isDirectory);
        if (path[indexAfterNodeModules] == '@')
        {
            indexAfterPackageName = MoveToNextDirectorySeparatorIfAvailable(path, indexAfterPackageName, isDirectory);
        }
        return TsPathUtil.RootedDirectoryPathFromAbsolute(path[..indexAfterPackageName]);
    }

    public static (string packageName, string rest) ParsePackageName(string moduleName)
    {
        int idx = moduleName.IndexOf('/');
        if (moduleName.Length > 0 && moduleName[0] == '@')
        {
            int offset = idx + 1;
            idx = moduleName.AsSpan(offset).IndexOf('/');
            if (idx != -1) idx += offset;
        }
        if (idx == -1) return (moduleName, "");
        return (moduleName[..idx], moduleName[(idx + 1)..]);
    }

    public static string MangleScopedPackageName(string packageName)
    {
        if (packageName.Length > 0 && packageName[0] == '@')
        {
            int idx = packageName.IndexOf('/');
            if (idx == -1) return packageName;
            return string.Concat(packageName.AsSpan(1, idx - 1), "__", packageName.AsSpan(idx + 1));
        }
        return packageName;
    }

    public static string UnmangleScopedPackageName(string packageName)
    {
        int i = packageName.IndexOf("__", StringComparison.Ordinal);
        if (i >= 0) return string.Concat("@", packageName.AsSpan(0, i), "/", packageName.AsSpan(i + 2));
        return packageName;
    }

    public static string GetTypesPackageName(string packageName) => "@types/" + MangleScopedPackageName(packageName);

    public static string GetPackageNameFromTypesPackageName(string mangledName)
    {
        string withoutAtTypePrefix = mangledName.StartsWith("@types/", StringComparison.Ordinal) ? mangledName["@types/".Length..] : mangledName;
        if (withoutAtTypePrefix != mangledName) return UnmangleScopedPackageName(withoutAtTypePrefix);
        return mangledName;
    }

    public static int ComparePatternKeys(string a, string b)
    {
        int aPatternIndex = a.IndexOf('*');
        int bPatternIndex = b.IndexOf('*');
        int baseLenA = aPatternIndex != -1 ? aPatternIndex + 1 : a.Length;
        int baseLenB = bPatternIndex != -1 ? bPatternIndex + 1 : b.Length;
        // UTF16: Go compares byte lengths; for the ASCII keys of package.json exports these agree.
        if (baseLenA > baseLenB) return -1;
        if (baseLenB > baseLenA) return 1;
        if (aPatternIndex == -1) return 1;
        if (bPatternIndex == -1) return -1;
        if (a.Length > b.Length) return -1;
        if (b.Length > a.Length) return 1;
        return 0;
    }

    /// <summary>
    /// Returns a DiagnosticMessage if we won't include a resolved module due to its extension. The message's
    /// parameters are the imported module name, and the filename it resolved to. This returns a diagnostic even if the
    /// module will be an untyped module.
    /// </summary>
    public static Message? GetResolutionDiagnostic(CompilerOptions options, ResolvedModule resolvedModule, SourceFile file)
    {
        Message? NeedJsx() => options.Jsx != JsxEmit.None ? null : Diagnostics.Module_0_was_resolved_to_1_but_jsx_is_not_set;

        Message? NeedAllowJs() =>
            options.GetAllowJS() || !options.NoImplicitAny.DefaultIfUnknown(options.Strict).IsTrue()
                ? null
                : Diagnostics.Could_not_find_a_declaration_file_for_module_0_1_implicitly_has_an_any_type;

        Message? NeedResolveJsonModule() =>
            options.GetResolveJsonModule() ? null : Diagnostics.Module_0_was_resolved_to_1_but_resolveJsonModule_is_not_used;

        Message? NeedAllowArbitraryExtensions() =>
            file.IsDeclarationFile || options.AllowArbitraryExtensions.IsTrue()
                ? null
                : Diagnostics.Module_0_was_resolved_to_1_but_allowArbitraryExtensions_is_not_set;

        if (resolvedModule.ResolvedUsingExtraExtensions) return null;

        switch (resolvedModule.Extension)
        {
            case TsPathUtil.ExtensionTs:
            case TsPathUtil.ExtensionDts:
            case TsPathUtil.ExtensionMts:
            case TsPathUtil.ExtensionDmts:
            case TsPathUtil.ExtensionCts:
            case TsPathUtil.ExtensionDcts:
                // These are always allowed.
                return null;
            case TsPathUtil.ExtensionTsx:
                return NeedJsx();
            case TsPathUtil.ExtensionJsx:
                return NeedJsx() ?? NeedAllowJs();
            case TsPathUtil.ExtensionJs:
            case TsPathUtil.ExtensionMjs:
            case TsPathUtil.ExtensionCjs:
                return NeedAllowJs();
            case TsPathUtil.ExtensionJson:
                return NeedResolveJsonModule();
            default:
                return NeedAllowArbitraryExtensions();
        }
    }

    /// <summary>Maps TS/JS/DTS extensions to the output JS-side extension. Returns "" if the extension is unsupported.</summary>
    public static string TryGetJSExtensionForFile(string fileName, CompilerOptions options)
    {
        string ext = TsPathUtil.TryGetExtensionFromPath(fileName);
        switch (ext)
        {
            case TsPathUtil.ExtensionTs:
            case TsPathUtil.ExtensionDts:
                return TsPathUtil.ExtensionJs;
            case TsPathUtil.ExtensionTsx:
                return options.Jsx == JsxEmit.Preserve ? TsPathUtil.ExtensionJsx : TsPathUtil.ExtensionJs;
            case TsPathUtil.ExtensionJs:
            case TsPathUtil.ExtensionJsx:
            case TsPathUtil.ExtensionJson:
                return ext;
            case TsPathUtil.ExtensionDmts:
            case TsPathUtil.ExtensionMts:
            case TsPathUtil.ExtensionMjs:
                return TsPathUtil.ExtensionMjs;
            case TsPathUtil.ExtensionDcts:
            case TsPathUtil.ExtensionCts:
            case TsPathUtil.ExtensionCjs:
                return TsPathUtil.ExtensionCjs;
            default:
                return "";
        }
    }

    public static string TryGetJSExtensionForFileName(RootedFilePath fileName, CompilerOptions options) =>
        TryGetJSExtensionForFile(fileName.AsString(), options);
}
