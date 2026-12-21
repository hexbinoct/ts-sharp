// Ported from TypeScript v7.1.2: tsc/internal/module/resolver.go (resolved .. tracer)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using TsSharp.DiagnosticMessages;
using TsSharp.TsPath;

namespace TsSharp.Module;

/// <summary>Go: <c>resolved</c>. A null <see cref="Resolved"/> means "continue searching" (Go's nil).</summary>
internal sealed class Resolved
{
    public RootedFilePath Path;
    public string Extension = "";
    public PackageId PackageId;
    public RootedFilePath OriginalPath;
    public bool ResolvedUsingTsExtension;
    public bool ResolvedUsingExtraExtensions;

    /// <summary>Go: <c>continueSearching()</c>.</summary>
    public static Resolved? ContinueSearching() => null;

    /// <summary>Go: <c>unresolved()</c>.</summary>
    public static Resolved Unresolved() => new();
}

internal static class ResolvedNilSafe
{
    /// <summary>Go: <c>(*resolved).shouldContinueSearching</c>.</summary>
    public static bool ShouldContinueSearching(this Resolved? r) => r is null;

    /// <summary>Go: <c>(*resolved).isResolved</c>.</summary>
    public static bool IsResolved(this Resolved? r) => r is not null && !r.Path.IsEmpty;
}

/// <summary>
/// Go: <c>resolutionCandidate</c> — a rooted, normalized lookup location. Its path omits any trailing separator;
/// DirectoryOnly preserves the resolver behavior that skips file lookup for candidates written with directory intent.
/// </summary>
internal struct ResolutionCandidate
{
    public RootedPath Path;
    public RootedDirectoryPath DirectoryPath;
    public bool DirectoryOnly;

    public static ResolutionCandidate FromNormalized(string path)
    {
        bool directoryOnly = TsPathUtil.HasTrailingDirectorySeparator(path);
        if (directoryOnly && path.Length > TsPathUtil.GetRootLength(path)) path = TsPathUtil.RemoveTrailingDirectorySeparator(path);
        return new ResolutionCandidate { Path = TsPathUtil.RootedPathFromNormalized(path), DirectoryOnly = directoryOnly };
    }

    /// <summary>Go: <c>resolveResolutionCandidate</c>.</summary>
    public static ResolutionCandidate Resolve(string path, params ReadOnlySpan<string> paths) => FromNormalized(TsPathUtil.ResolvePath(path, paths));

    public static ResolutionCandidate FromDirectory(RootedDirectoryPath directory) => new() { Path = directory.AsPath() };

    public static ResolutionCandidate FromFileName(RootedFilePath fileName) => new() { Path = fileName.AsPath() };

    public static ResolutionCandidate FromDirectoryPath(RootedDirectoryPath directory, string path)
    {
        string filePath = PathForDynamicResolution(directory, path, false);
        string directoryPath = PathForDynamicResolution(directory, path, true);
        return FromEncodedPaths(directory, filePath, directoryPath, TsPathUtil.HasTrailingDirectorySeparator(path));
    }

    public static ResolutionCandidate FromDynamicLogicalPath(RootedDirectoryPath directory, string path)
    {
        bool empty = path.Length == 0;
        bool directoryOnly = path.Length == 0 || TsPathUtil.HasTrailingDirectorySeparator(path);
        if (path.Length != 0 && directoryOnly) path = TsPathUtil.RemoveTrailingDirectorySeparator(path);
        if (empty) return new ResolutionCandidate { Path = directory.AsPath(), DirectoryOnly = true };
        return FromEncodedPaths(directory, TsPathUtil.EncodeDynamicRelativeURIPath(path), TsPathUtil.EncodeDynamicRelativeURIDirectoryPath(path), directoryOnly);
    }

    public static ResolutionCandidate FromDiskLogicalPath(RootedDirectoryPath directory, string path, bool directoryOnly)
    {
        if (path.Length != 0 && directoryOnly) path = TsPathUtil.RemoveTrailingDirectorySeparator(path);
        if (path.Length == 0) return new ResolutionCandidate { Path = directory.AsPath(), DirectoryOnly = directoryOnly };
        return new ResolutionCandidate { Path = directory.ResolveFileFromNormalizedRelative(path).AsPath(), DirectoryOnly = directoryOnly };
    }

    public static ResolutionCandidate FromEncodedPaths(RootedDirectoryPath directory, string filePath, string directoryPath, bool directoryOnly)
    {
        if (filePath == directoryPath)
        {
            // File and directory resolution of the same input are identical.
            return new ResolutionCandidate { Path = directory.ResolveFile(filePath).AsPath(), DirectoryOnly = directoryOnly };
        }
        RootedDirectoryPath resolvedDirectoryPath = directory.ResolveDirectory(directoryPath);
        if (directoryOnly) return new ResolutionCandidate { Path = resolvedDirectoryPath.AsPath(), DirectoryOnly = true };
        var candidate = new ResolutionCandidate { Path = directory.ResolveFile(filePath).AsPath() };
        if (resolvedDirectoryPath.AsPath() != candidate.Path) candidate.DirectoryPath = resolvedDirectoryPath;
        return candidate;
    }

    /// <summary>Go: <c>pathForDynamicResolution</c>.</summary>
    public static string PathForDynamicResolution(RootedDirectoryPath directory, string path, bool directoryOnly)
    {
        if (TsPathUtil.IsEncodedDynamicFileName(directory.AsString()) && !TsPathUtil.PathIsAbsolute(path))
        {
            return directoryOnly ? TsPathUtil.EncodeDynamicDirectorySpecifier(path) : TsPathUtil.EncodeDynamicModuleSpecifier(path);
        }
        return path;
    }

    public static ResolutionCandidate FromRelativePath(RootedDirectoryPath directory, RelativePath path)
    {
        bool directoryOnly = path.IsEmpty || path.HasTrailingDirectorySeparator();
        if (!path.IsEmpty && directoryOnly) path = path.WithoutTrailingDirectorySeparator();
        if (path.IsEmpty) return new ResolutionCandidate { Path = directory.AsPath(), DirectoryOnly = true };
        return new ResolutionCandidate { Path = directory.ResolveRelativeFile(path).AsPath(), DirectoryOnly = directoryOnly };
    }

    public readonly string AsString() =>
        DirectoryOnly ? TsPathUtil.EnsureTrailingDirectorySeparator(Path.AsString()) : Path.AsString();

    /// <summary>Go: <c>String()</c> (used when the candidate is a trace argument).</summary>
    public readonly override string ToString() => AsString();

    public readonly RootedDirectoryPath AsDirectoryPath() =>
        !DirectoryPath.IsEmpty ? DirectoryPath : TsPathUtil.RootedDirectoryPathFromPath(Path);

    public readonly RootedDirectoryPath Directory() => Path.Directory();

    public readonly bool HasTrailingDirectorySeparator() => DirectoryOnly;

    public readonly FileNameStem RemoveFileExtension() => TsPathUtil.RootedFilePathFromPath(Path).RemoveFileExtension();

    public readonly FileNameStem RemoveExtension(string extension) => TsPathUtil.RootedFilePathFromPath(Path).RemoveExtension(extension);

    public readonly ResolutionCandidate Resolve(string path) => FromDirectoryPath(TsPathUtil.RootedDirectoryPathFromPath(Path), path);

    public readonly bool HasDirectoryPrefix(RootedDirectoryPath directory)
    {
        (RelativePath relative, bool ok) = Path.RelativeTo(directory);
        return ok && (!relative.IsEmpty || DirectoryOnly);
    }

    public readonly RelativePath RelativeToDirectory(RootedDirectoryPath directory)
    {
        (RelativePath relative, bool ok) = Path.RelativeTo(directory);
        if (!ok) throw new InvalidOperationException("resolution candidate must be within prefix");
        return DirectoryOnly ? relative.WithTrailingDirectorySeparator() : relative;
    }

    public readonly (FileNameStem extensionless, string extension) SplitExtension(string[]? extraExtensions)
    {
        RootedFilePath fileName = TsPathUtil.RootedFilePathFromPath(Path);
        string extension = fileName.Extension();
        FileNameStem extensionless = RemoveFileExtension();
        if (extensionless.AsString() == Path.AsString())
        {
            extension = fileName.LongestExtension(extraExtensions ?? [], CaseSensitivity.CaseSensitive);
            if (extension.Length == 0)
            {
                string path = Path.AsString();
                extension = path[path.LastIndexOf('.')..];
            }
            extensionless = RemoveExtension(extension);
        }
        return (extensionless, extension);
    }
}

/// <summary>Go: <c>module.DiagAndArgs</c> — one trace line: a message and its (unformatted) arguments.</summary>
public readonly record struct DiagAndArgs(Message Message, object?[] Args);

/// <summary>Go: <c>tracer</c>. A null tracer means tracing is off (Go's nil receiver).</summary>
internal sealed class Tracer
{
    private readonly List<DiagAndArgs> _traces = [];

    public void Write(Message diag, params ReadOnlySpan<object?> args) => _traces.Add(new DiagAndArgs(diag, args.ToArray()));

    public DiagAndArgs[] GetTraces() => _traces.ToArray();

    public void TraceResolutionUsingProjectReference(IResolvedProjectReference? redirectedReference)
    {
        if (redirectedReference is not null && redirectedReference.CompilerOptions() is not null)
        {
            Write(Diagnostics.Using_compiler_options_of_project_reference_redirect_0, redirectedReference.ConfigName());
        }
    }

    public void TraceTypeReferenceDirectiveResult(string typeReferenceDirectiveName, ResolvedTypeReferenceDirective result)
    {
        if (!result.IsResolved())
        {
            Write(Diagnostics.Type_reference_directive_0_was_not_resolved, typeReferenceDirectiveName);
        }
        else if (!string.IsNullOrEmpty(result.PackageId.Name))
        {
            Write(Diagnostics.Type_reference_directive_0_was_successfully_resolved_to_1_with_Package_ID_2_primary_Colon_3,
                typeReferenceDirectiveName, result.ResolvedFileName, result.PackageId.ToString(), result.Primary);
        }
        else
        {
            Write(Diagnostics.Type_reference_directive_0_was_successfully_resolved_to_1_primary_Colon_2,
                typeReferenceDirectiveName, result.ResolvedFileName, result.Primary);
        }
    }
}
