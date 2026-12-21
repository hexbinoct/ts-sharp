// Ported from TypeScript v7.1.2: tsc/internal/modulespecifiers/types.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using TsSharp.Ast;
using TsSharp.Core;
using TsSharp.Module;
using TsSharp.OutputPathing;
using TsSharp.PackageJsonParsing;
using TsSharp.Symlinks;
using TsSharp.TsOptions;
using TsSharp.TsPath;

namespace TsSharp.ModuleSpecifiers;

/// <summary>
/// Go: <c>modulespecifiers.SourceFileForSpecifierGeneration</c>. Go's interface has PathKey() and FileName(), the method
/// set of <c>ast.HasFileName</c>, so Go passes it wherever a HasFileName is wanted; here it extends HasFileName.
/// </summary>
public interface SourceFileForSpecifierGeneration : HasFileName
{
    /// <summary>Go: <c>Imports() []*ast.StringLiteralLike</c>.</summary>
    Node[] Imports();

    bool IsJS();
}

/// <summary>Go: <c>modulespecifiers.CheckerShape</c>.</summary>
public interface CheckerShape
{
    Symbol GetSymbolAtLocation(Node node);

    Symbol GetAliasedSymbol(Symbol symbol);
}

/// <summary>Go: <c>modulespecifiers.ResultKind</c>.</summary>
public enum ResultKind : byte
{
    None = 0,
    NodeModules = 1,
    Paths = 2,
    Redirect = 3,
    Relative = 4,
    Ambient = 5,
}

/// <summary>Go: <c>modulespecifiers.ModuleSpecifiersResult</c>.</summary>
public struct ModuleSpecifiersResult
{
    public ModuleSpecifier[]? Specifiers;
    public ResultKind Kind;
    /// <summary>Used to construct an import attributes node, if one is needed.</summary>
    public Symbol? AmbientModuleSymbol;
}

/// <summary>Go: <c>modulespecifiers.ModulePath</c>.</summary>
public struct ModulePath
{
    public RootedFilePath FileName;
    public bool IsInNodeModules;
    public bool IsRedirect;
}

/// <summary>
/// Go: <c>modulespecifiers.ModuleSpecifierGenerationHost</c>. Its CommonSourceDirectory,
/// ContentMapperExtensionForFileName, ContentMapperExtensionRewrites and CaseSensitivity methods are the method set of
/// <c>outputpaths.OutputPathsHost</c>, as which Go passes it; here it extends OutputPathsHost.
/// </summary>
public interface ModuleSpecifierGenerationHost : OutputPathsHost
{
    // GetModuleResolutionCache() any // !!! TODO: adapt new resolution cache model
    KnownSymlinks? GetSymlinkCache();
    // GetFileIncludeReasons() any // !!! TODO: adapt new resolution cache model
    // CommonSourceDirectory, ContentMapperExtensionForFileName, ContentMapperExtensionRewrites: from OutputPathsHost.
    RootedDirectoryPath GetGlobalTypingsCacheLocation();
    // CaseSensitivity: from OutputPathsHost.
    RootedDirectoryPath BaseDirectory();

    SourceOutputAndProjectReference? GetProjectReferenceFromSource(PathKey path);

    RootedFilePath[]? GetRedirectTargets(PathKey path);

    RootedFilePath GetSourceOfProjectReferenceIfOutputIncluded(HasFileName file);

    bool FileExists(RootedFilePath path);

    RootedDirectoryPath GetNearestAncestorDirectoryWithPackageJson(RootedDirectoryPath dirname);

    InfoCacheEntry? GetPackageJsonInfo(RootedFilePath pkgJsonPath);

    /// <summary>Go returns <c>core.ResolutionMode</c> (= ModuleKind).</summary>
    ModuleKind GetDefaultResolutionModeForFile(HasFileName file);

    ResolvedModule? GetResolvedModuleFromModuleSpecifier(HasFileName file, Node moduleSpecifier);

    ModuleKind GetModeForUsageLocation(HasFileName file, Node moduleSpecifier);
}

/// <summary>Go: <c>modulespecifiers.ImportModuleSpecifierPreference</c> (a Go string type; values are these constants).</summary>
public static class ImportModuleSpecifierPreference
{
    public const string None = ""; // !!!
    public const string Shortest = "shortest";
    public const string ProjectRelative = "project-relative";
    public const string Relative = "relative";
    public const string NonRelative = "non-relative";
}

/// <summary>Go: <c>modulespecifiers.ImportModuleSpecifierEndingPreference</c> (a Go string type; values are these constants).</summary>
public static class ImportModuleSpecifierEndingPreference
{
    public const string None = ""; // !!!
    public const string Auto = "auto";
    public const string Minimal = "minimal";
    public const string Index = "index";
    public const string Js = "js";
}

/// <summary>Go: <c>modulespecifiers.UserPreferences</c>. The string fields' zero value (null) is Go's "".</summary>
public struct UserPreferences
{
    /// <summary>One of <see cref="ImportModuleSpecifierPreference"/>.</summary>
    public string? ImportModuleSpecifierPreference;
    /// <summary>One of <see cref="ImportModuleSpecifierEndingPreference"/>.</summary>
    public string? ImportModuleSpecifierEnding;
    public string[]? AutoImportSpecifierExcludeRegexes;
}

/// <summary>Go: <c>modulespecifiers.ModuleSpecifierOptions</c>.</summary>
public struct ModuleSpecifierOptions
{
    /// <summary>Go: <c>core.ResolutionMode</c>.</summary>
    public ModuleKind OverrideImportMode;
}

/// <summary>Go: <c>modulespecifiers.RelativePreferenceKind</c>.</summary>
public enum RelativePreferenceKind : byte
{
    Relative = 0,
    NonRelative = 1,
    Shortest = 2,
    ExternalNonRelative = 3,
}

/// <summary>Go: <c>modulespecifiers.ModuleSpecifierEnding</c>.</summary>
public enum ModuleSpecifierEnding : byte
{
    Minimal = 0,
    Index = 1,
    JsExtension = 2,
    TsExtension = 3,
}

/// <summary>Go: <c>modulespecifiers.MatchingMode</c>.</summary>
public enum MatchingMode : byte
{
    Exact = 0,
    Directory = 1,
    Pattern = 2,
}
