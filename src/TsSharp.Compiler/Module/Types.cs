// Ported from TypeScript v7.1.2: tsc/internal/module/types.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.ContentMapping;
using TsSharp.Core;
using TsSharp.TsPath;
using TsSharp.Vfs;

namespace TsSharp.Module;

/// <summary>Go: <c>module.ResolutionHost</c>.</summary>
public interface IResolutionHost
{
    IFS FS();

    RootedDirectoryPath GetCurrentDirectory();
}

/// <summary>Go: <c>module.Resolver</c>. Go's <c>core.ResolutionMode</c> is <see cref="ModuleKind"/>.</summary>
public interface IResolver
{
    RootedDirectoryPath BaseDirectory();

    (ResolvedModule? module, DiagAndArgs[]? traces, Exception? err) ResolveModuleName(
        string moduleName, RootedFilePath containingFile, ModuleKind resolutionMode, IResolvedProjectReference? redirectedReference);

    (ResolvedModule? module, DiagAndArgs[]? traces, Exception? err) ResolveModuleNameFromDirectory(
        string moduleName, RootedDirectoryPath containingDirectory, ModuleKind resolutionMode);

    (ResolvedTypeReferenceDirective directive, DiagAndArgs[]? traces) ResolveTypeReferenceDirective(
        string typeReferenceDirectiveName, RootedFilePath containingFile, ModuleKind resolutionMode, IResolvedProjectReference? redirectedReference);

    ResolutionData GetResolutionData();
}

/// <summary>Go: <c>module.ModeAwareCacheKey</c>.</summary>
public readonly record struct ModeAwareCacheKey(string Name, ModuleKind Mode);

/// <summary>Go: <c>module.ResolvedProjectReference</c>.</summary>
public interface IResolvedProjectReference
{
    RootedFilePath ConfigName();

    CompilerOptions? CompilerOptions();

    string[]? ContentMapperExtensions();

    FileMatcher? ContentMapperFileMatcher();
}

/// <summary>Go: <c>module.NodeResolutionFeatures</c>.</summary>
[Flags]
public enum NodeResolutionFeatures : int
{
    None = 0,
    Imports = 1 << 0,
    SelfName = 1 << 1,
    Exports = 1 << 2,
    ExportsPatternTrailers = 1 << 3,

    /// <summary>allowing `#/` root imports in package.json imports field; not supported until mass adoption -
    /// https://github.com/nodejs/node/pull/60864</summary>
    ImportsPatternRoot = 1 << 4,

    All = Imports | SelfName | Exports | ExportsPatternTrailers | ImportsPatternRoot,
    Node16Default = Imports | SelfName | Exports | ExportsPatternTrailers,
    NodeNextDefault = All,
    BundlerDefault = Imports | SelfName | Exports | ExportsPatternTrailers | ImportsPatternRoot,
}

/// <summary>Go: <c>module.PackageId</c>.</summary>
public struct PackageId : IEquatable<PackageId>
{
    public string Name;
    public string SubModuleName;
    public string Version;
    public string PeerDependencies;

    /// <summary>Go: <c>String()</c>.</summary>
    public readonly override string ToString() => PackageName() + "@" + (Version ?? "") + (PeerDependencies ?? "");

    public readonly string PackageName() =>
        !string.IsNullOrEmpty(SubModuleName) ? (Name ?? "") + "/" + SubModuleName : Name ?? "";

    public readonly bool Equals(PackageId other) =>
        (Name ?? "") == (other.Name ?? "") && (SubModuleName ?? "") == (other.SubModuleName ?? "") &&
        (Version ?? "") == (other.Version ?? "") && (PeerDependencies ?? "") == (other.PeerDependencies ?? "");

    public readonly override bool Equals(object? obj) => obj is PackageId other && Equals(other);

    public readonly override int GetHashCode() => HashCode.Combine(Name ?? "", SubModuleName ?? "", Version ?? "", PeerDependencies ?? "");

    public static bool operator ==(PackageId left, PackageId right) => left.Equals(right);

    public static bool operator !=(PackageId left, PackageId right) => !left.Equals(right);
}

/// <summary>Go: <c>module.ResolvedModule</c>.</summary>
public sealed class ResolvedModule
{
    public Diagnostic[]? ResolutionDiagnostics;
    public RootedFilePath ResolvedFileName;
    public PathKey ResolvedPath;
    public RootedFilePath OriginalPath;
    public string Extension = "";
    public bool ResolvedUsingTsExtension;
    public bool ResolvedUsingExtraExtensions;
    public bool IsExternalLibraryImport;
    public bool IsCustomResolution;
    public PackageId PackageId;
    public RootedFilePath AlternateResult;

    /// <summary>UnclaimedContentMapperFile is a file found during a failed resolution that was skipped because its
    /// content mapper extension is outside every mapper's include.</summary>
    public RootedFilePath UnclaimedContentMapperFile;
}

/// <summary>Go: <c>module.ResolvedTypeReferenceDirective</c>.</summary>
public sealed class ResolvedTypeReferenceDirective
{
    public Diagnostic[]? ResolutionDiagnostics;
    public bool Primary;
    public RootedFilePath ResolvedFileName;
    public PathKey ResolvedPath;
    public RootedFilePath OriginalPath;
    public PackageId PackageId;
    public bool IsExternalLibraryImport;
}

public static class ResolvedExtensions
{
    /// <summary>Go: <c>(*ResolvedModule).IsResolved</c> (nil-safe).</summary>
    public static bool IsResolved(this ResolvedModule? r) => r is not null && !r.ResolvedFileName.IsEmpty;

    /// <summary>Go: <c>(*ResolvedTypeReferenceDirective).IsResolved</c>.</summary>
    public static bool IsResolved(this ResolvedTypeReferenceDirective r) => !r.ResolvedFileName.IsEmpty;
}

/// <summary>Go: <c>module.extensions</c>.</summary>
[Flags]
internal enum Extensions : int
{
    None = 0,
    TypeScript = 1 << 0,
    JavaScript = 1 << 1,
    Declaration = 1 << 2,
    Json = 1 << 3,

    ImplementationFiles = TypeScript | JavaScript,
}

internal static class ExtensionsExtensions
{
    extension(Extensions e)
    {
        /// <summary>Go: <c>extensions.String()</c>.</summary>
        public string String()
        {
            var result = new List<string>(4);
            if ((e & Extensions.TypeScript) != 0) result.Add("TypeScript");
            if ((e & Extensions.JavaScript) != 0) result.Add("JavaScript");
            if ((e & Extensions.Declaration) != 0) result.Add("Declaration");
            if ((e & Extensions.Json) != 0) result.Add("JSON");
            return string.Join(", ", result);
        }

        /// <summary>Go: <c>extensions.Array()</c>.</summary>
        public string[] Array()
        {
            var result = new List<string>();
            if ((e & Extensions.TypeScript) != 0) result.AddRange(TsPathUtil.SupportedTSImplementationExtensions);
            if ((e & Extensions.JavaScript) != 0) result.AddRange(TsPathUtil.SupportedJSExtensionsFlat);
            if ((e & Extensions.Declaration) != 0) result.AddRange(TsPathUtil.SupportedDeclarationExtensions);
            if ((e & Extensions.Json) != 0) result.Add(TsPathUtil.ExtensionJson);
            return result.ToArray();
        }
    }
}
