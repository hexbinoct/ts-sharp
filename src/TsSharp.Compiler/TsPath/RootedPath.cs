// Ported from TypeScript v7.1.2: tsc/internal/tspath/rooted_path.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using TsSharp.Core;

namespace TsSharp.TsPath;

// Design of the Go "distinct string types" (type X string):
// Each is a readonly struct wrapping one string reference, so it costs exactly what a string costs (no boxing, no
// extra allocation) while keeping Go's compile-time separation between path kinds.
//  - default(X) is Go's zero value "": AsString() returns "" for it and it equals (X)"".
//  - Go's conversion X(s) is the explicit operator (X)s; string(x) is (string)x or x.AsString().
//  - Go conversions between types with the same underlying type (RootedPath <-> RootedFilePath <->
//    RootedDirectoryPath) are explicit operators too; Go methods such as AsPath() are kept.
//  - == / Equals / GetHashCode are ordinal on the text (Go string equality). CompareTo orders by code points,
//    i.e. Go's `<` / cmp.Compare on the underlying string, so the types can be sorted like Go sorts them.
//  - IsEmpty replaces Go's `x == ""`.

/// <summary>
/// RootedPath is a rooted, slash-normalized, lexically normalized path that may
/// represent either a file or a directory. It preserves path casing. Its zero
/// value is a valid sentinel. (Go: <c>type RootedPath string</c>.)
/// </summary>
[DebuggerDisplay("{AsString(),nq}")]
public readonly partial struct RootedPath : IEquatable<RootedPath>, IComparable<RootedPath>
{
    private readonly string? _value;

    internal RootedPath(string? value) => _value = value;

    /// <summary>Go: <c>RootedPath(s)</c> (unchecked conversion).</summary>
    public static explicit operator RootedPath(string? value) => new(value);

    /// <summary>Go: <c>string(p)</c>.</summary>
    public static explicit operator string(RootedPath path) => path.AsString();

    /// <summary>Go: <c>p == ""</c>.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    public bool Equals(RootedPath other) => string.Equals(AsString(), other.AsString());

    public override bool Equals(object? obj) => obj is RootedPath other && Equals(other);

    public override int GetHashCode() => StringUtil.HashPath(AsString());

    public static bool operator ==(RootedPath left, RootedPath right) => left.Equals(right);

    public static bool operator !=(RootedPath left, RootedPath right) => !left.Equals(right);

    public int CompareTo(RootedPath other) => Compare(other);

    public override string ToString() => AsString();
}

/// <summary>
/// RootedFilePath is a RootedPath intended to be used as a file path. It does
/// not assert that the path exists or is a file on a filesystem. (Go: <c>type RootedFilePath RootedPath</c>.)
/// </summary>
[DebuggerDisplay("{AsString(),nq}")]
public readonly partial struct RootedFilePath : IEquatable<RootedFilePath>, IComparable<RootedFilePath>
{
    private readonly string? _value;

    internal RootedFilePath(string? value) => _value = value;

    /// <summary>Go: <c>RootedFilePath(s)</c> (unchecked conversion).</summary>
    public static explicit operator RootedFilePath(string? value) => new(value);

    /// <summary>Go: <c>string(f)</c>.</summary>
    public static explicit operator string(RootedFilePath path) => path.AsString();

    /// <summary>Go: <c>RootedFilePath(p)</c>.</summary>
    public static explicit operator RootedFilePath(RootedPath path) => new(path.AsString());

    /// <summary>Go: <c>RootedPath(f)</c>; same as <see cref="AsPath"/>.</summary>
    public static explicit operator RootedPath(RootedFilePath path) => new(path.AsString());

    /// <summary>Go: <c>RootedFilePath(d)</c>.</summary>
    public static explicit operator RootedFilePath(RootedDirectoryPath path) => new(path.AsString());

    /// <summary>Go: <c>RootedDirectoryPath(f)</c>.</summary>
    public static explicit operator RootedDirectoryPath(RootedFilePath path) => new(path.AsString());

    /// <summary>Go: <c>f == ""</c>.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    public bool Equals(RootedFilePath other) => string.Equals(AsString(), other.AsString());

    public override bool Equals(object? obj) => obj is RootedFilePath other && Equals(other);

    public override int GetHashCode() => StringUtil.HashPath(AsString());

    public static bool operator ==(RootedFilePath left, RootedFilePath right) => left.Equals(right);

    public static bool operator !=(RootedFilePath left, RootedFilePath right) => !left.Equals(right);

    public int CompareTo(RootedFilePath other) => Compare(other);

    public override string ToString() => AsString();
}

/// <summary>
/// FileNameStem is a rooted filename prefix, not a normalized path. Removing
/// an extension can leave a trailing separator or a "." or ".." component.
/// Complete the stem with AppendSuffix before using it as a path. (Go: <c>type FileNameStem string</c>.)
/// </summary>
[DebuggerDisplay("{AsString(),nq}")]
public readonly struct FileNameStem : IEquatable<FileNameStem>, IComparable<FileNameStem>
{
    private readonly string? _value;

    internal FileNameStem(string? value) => _value = value;

    /// <summary>Go: <c>FileNameStem(s)</c> (unchecked conversion).</summary>
    public static explicit operator FileNameStem(string? value) => new(value);

    /// <summary>Go: <c>string(s)</c>.</summary>
    public static explicit operator string(FileNameStem stem) => stem.AsString();

    /// <summary>Go: <c>s == ""</c>.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    public bool Equals(FileNameStem other) => string.Equals(AsString(), other.AsString());

    public override bool Equals(object? obj) => obj is FileNameStem other && Equals(other);

    public override int GetHashCode() => StringUtil.HashPath(AsString());

    public static bool operator ==(FileNameStem left, FileNameStem right) => left.Equals(right);

    public static bool operator !=(FileNameStem left, FileNameStem right) => !left.Equals(right);

    /// <summary>Go's <c>&lt;</c> on the underlying string (code point order).</summary>
    public int CompareTo(FileNameStem other) => StringUtil.CompareCodePoints(AsString(), other.AsString());

    public override string ToString() => AsString();

    public string AsString() => _value ?? "";

    public RootedFilePath AppendSuffix(string suffix)
    {
        TsPathUtil.ValidateFileNameSuffix(AsString(), suffix);
        string result = AsString() + suffix;
        if (result == "")
        {
            return default;
        }
        return TsPathUtil.RootedFilePathFromNormalized(result);
    }
}

/// <summary>
/// RootedDirectoryPath is a RootedPath intended to be used as a directory path.
/// It does not assert that the path exists or is a directory on a filesystem,
/// and does not guarantee a trailing directory separator. (Go: <c>type RootedDirectoryPath RootedPath</c>.)
/// </summary>
[DebuggerDisplay("{AsString(),nq}")]
public readonly partial struct RootedDirectoryPath : IEquatable<RootedDirectoryPath>, IComparable<RootedDirectoryPath>
{
    private readonly string? _value;

    internal RootedDirectoryPath(string? value) => _value = value;

    /// <summary>Go: <c>RootedDirectoryPath(s)</c> (unchecked conversion).</summary>
    public static explicit operator RootedDirectoryPath(string? value) => new(value);

    /// <summary>Go: <c>string(d)</c>.</summary>
    public static explicit operator string(RootedDirectoryPath path) => path.AsString();

    /// <summary>Go: <c>RootedDirectoryPath(p)</c>.</summary>
    public static explicit operator RootedDirectoryPath(RootedPath path) => new(path.AsString());

    /// <summary>Go: <c>RootedPath(d)</c>; same as <see cref="AsPath"/>.</summary>
    public static explicit operator RootedPath(RootedDirectoryPath path) => new(path.AsString());

    /// <summary>Go: <c>d == ""</c>.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    public bool Equals(RootedDirectoryPath other) => string.Equals(AsString(), other.AsString());

    public override bool Equals(object? obj) => obj is RootedDirectoryPath other && Equals(other);

    public override int GetHashCode() => StringUtil.HashPath(AsString());

    public static bool operator ==(RootedDirectoryPath left, RootedDirectoryPath right) => left.Equals(right);

    public static bool operator !=(RootedDirectoryPath left, RootedDirectoryPath right) => !left.Equals(right);

    public int CompareTo(RootedDirectoryPath other) => Compare(other);

    public override string ToString() => AsString();
}

public static partial class TsPathUtil
{
    /// <summary>ToRootedPath resolves path against currentDirectory and normalizes it.</summary>
    public static RootedPath ToRootedPath(string path, RootedDirectoryPath currentDirectory)
    {
        if (path == "")
        {
            throw new InvalidOperationException("path must not be empty");
        }
        if (HasRootedURLSuffix(path))
        {
            throw new InvalidOperationException("path must not contain a URL query or fragment");
        }
        if (GetEncodedRootLength(path) == 0 && HasURLRoot(currentDirectory.AsString()) && ContainsQueryOrFragment(path))
        {
            throw new InvalidOperationException("relative URL path must not contain a query or fragment");
        }
        string normalized = GetNormalizedAbsolutePathFromDirectory(path, currentDirectory);
        if (GetEncodedRootLength(normalized) == 0 || HasRootedURLSuffix(normalized))
        {
            throw new InvalidOperationException("path must be rooted");
        }
        return new RootedPath(EnsureRootedPathRootSeparator(normalized));
    }

    // strings.ContainsAny(path, "?#")
    private static bool ContainsQueryOrFragment(string path) => path.AsSpan().IndexOfAny('?', '#') >= 0;

    // strings.ContainsAny(s, `/\`)
    internal static bool ContainsAnyDirectorySeparator(string s) => s.AsSpan().IndexOfAny('/', '\\') >= 0;

    /// <summary>
    /// RootedPathFromAbsolute validates and normalizes an absolute path, including
    /// converting platform directory separators to '/'.
    /// </summary>
    public static RootedPath RootedPathFromAbsolute(string path)
    {
        (RootedPath result, bool ok) = TryRootedPathFromAbsolute(path);
        if (!ok)
        {
            throw new InvalidOperationException("path must be absolute");
        }
        return result;
    }

    /// <summary>
    /// TryRootedPathFromAbsolute validates and normalizes an absolute path,
    /// including converting platform directory separators to '/'.
    /// </summary>
    public static (RootedPath path, bool ok) TryRootedPathFromAbsolute(string path)
    {
        if (HasRootedURLSuffix(path) || !PathIsAbsolute(path))
        {
            return (default, false);
        }
        return (new RootedPath(EnsureRootedPathRootSeparator(GetNormalizedAbsolutePath(path, default))), true);
    }

    internal static string EnsureRootedPathRootSeparator(string path)
    {
        if (GetRootLength(path) == path.Length)
        {
            if (!HasTrailingDirectorySeparator(path))
            {
                return path + "/";
            }
        }
        return path;
    }

    /// <summary>
    /// RootedPathFromNormalized validates a path that is already rooted and
    /// normalized without changing it.
    /// </summary>
    public static RootedPath RootedPathFromNormalized(string path)
    {
        (RootedPath result, bool ok) = TryRootedPathFromNormalized(path);
        if (!ok)
        {
            throw new InvalidOperationException("path must be rooted and normalized: " + path);
        }
        return result;
    }

    /// <summary>
    /// TryRootedPathFromNormalized validates a path that is already rooted and
    /// normalized without changing it.
    /// </summary>
    public static (RootedPath path, bool ok) TryRootedPathFromNormalized(string path)
    {
        if (HasRootedURLSuffix(path))
        {
            return (default, false);
        }
        int rootLength = GetEncodedRootLength(path);
        if (rootLength < 0)
        {
            rootLength = ~rootLength;
        }
        if (path == "" ||
            rootLength == 0 ||
            path.Contains('\\') ||
            rootLength < path.Length && path[rootLength] == '/' ||
            HasRelativePathSegment(path.AsSpan(rootLength)) ||
            path.Length == rootLength && !HasTrailingDirectorySeparator(path) ||
            path.Length > rootLength && HasTrailingDirectorySeparator(path))
        {
            return (default, false);
        }
        return (new RootedPath(path), true);
    }

    internal static bool HasRootedURLSuffix(string path)
    {
        if (!HasURLRoot(path))
        {
            return false;
        }
        // _, afterScheme, _ := strings.Cut(path, urlSchemeSeparator)
        ReadOnlySpan<char> afterScheme = path.AsSpan(path.IndexOf(UrlSchemeSeparator, StringComparison.Ordinal) + UrlSchemeSeparator.Length);
        return afterScheme.IndexOfAny('?', '#') != -1;
    }

    internal static bool HasURLRoot(string path) =>
        GetEncodedRootLength(path) < 0 && path.Contains(UrlSchemeSeparator, StringComparison.Ordinal);

    /// <summary>
    /// ToRootedFilePath resolves fileName against currentDirectory, normalizes it,
    /// and gives it file intent.
    /// </summary>
    public static RootedFilePath ToRootedFilePath(string fileName, RootedDirectoryPath currentDirectory) =>
        (RootedFilePath)ToRootedPath(fileName, currentDirectory);

    /// <summary>
    /// RootedFilePathFromAbsolute validates and normalizes an absolute path,
    /// including converting platform directory separators to '/', then gives it
    /// file intent.
    /// </summary>
    public static RootedFilePath RootedFilePathFromAbsolute(string fileName) =>
        (RootedFilePath)RootedPathFromAbsolute(fileName);

    /// <summary>
    /// TryRootedFilePathFromAbsolute validates and normalizes an absolute path,
    /// including converting platform directory separators to '/', then gives it
    /// file intent.
    /// </summary>
    public static (RootedFilePath path, bool ok) TryRootedFilePathFromAbsolute(string fileName)
    {
        (RootedPath path, bool ok) = TryRootedPathFromAbsolute(fileName);
        return ((RootedFilePath)path, ok);
    }

    /// <summary>
    /// RootedFilePathFromNormalized validates a path that is already rooted and
    /// normalized without changing it, then gives it file intent.
    /// </summary>
    public static RootedFilePath RootedFilePathFromNormalized(string fileName) =>
        (RootedFilePath)RootedPathFromNormalized(fileName);

    /// <summary>
    /// TryRootedFilePathFromNormalized validates a path that is already rooted and
    /// normalized without changing it, then gives it file intent.
    /// </summary>
    public static (RootedFilePath path, bool ok) TryRootedFilePathFromNormalized(string fileName)
    {
        (RootedPath path, bool ok) = TryRootedPathFromNormalized(fileName);
        return ((RootedFilePath)path, ok);
    }

    /// <summary>
    /// ToRootedDirectoryPath resolves directory against currentDirectory,
    /// normalizes it, and gives it directory intent.
    /// </summary>
    public static RootedDirectoryPath ToRootedDirectoryPath(string directory, RootedDirectoryPath currentDirectory) =>
        (RootedDirectoryPath)ToRootedPath(directory, currentDirectory);

    /// <summary>
    /// RootedDirectoryPathFromAbsolute validates and normalizes an absolute path,
    /// including converting platform directory separators to '/', then gives it
    /// directory intent.
    /// </summary>
    public static RootedDirectoryPath RootedDirectoryPathFromAbsolute(string directory) =>
        (RootedDirectoryPath)RootedPathFromAbsolute(directory);

    /// <summary>
    /// RootedDirectoryPathFromNormalized validates a path that is already rooted
    /// and normalized without changing it, then gives it directory intent.
    /// </summary>
    public static RootedDirectoryPath RootedDirectoryPathFromNormalized(string directory) =>
        (RootedDirectoryPath)RootedPathFromNormalized(directory);

    /// <summary>RootedFilePathFromPath gives a RootedPath file intent without changing it.</summary>
    public static RootedFilePath RootedFilePathFromPath(RootedPath path) => (RootedFilePath)path;

    /// <summary>
    /// RootedDirectoryPathFromPath gives a RootedPath directory intent without
    /// changing it.
    /// </summary>
    public static RootedDirectoryPath RootedDirectoryPathFromPath(RootedPath path) => (RootedDirectoryPath)path;
}

public readonly partial struct RootedFilePath
{
    public string AsString() => _value ?? "";

    /// <summary>Compare returns the case-sensitive lexical ordering of the normalized path text.</summary>
    public int Compare(RootedFilePath other) => StringUtil.CompareCodePoints(AsString(), other.AsString());

    public RootedPath AsPath() => new(AsString());

    public ModuleSpecifier AsModuleSpecifier() => new(AsString());
}

public readonly partial struct RootedPath
{
    public string AsString() => _value ?? "";

    /// <summary>Compare returns the case-sensitive lexical ordering of the normalized path text.</summary>
    public int Compare(RootedPath other) => StringUtil.CompareCodePoints(AsString(), other.AsString());

    public RootedDirectoryPath Directory()
    {
        string path = AsString();
        int rootLength = TsPathUtil.GetRootLength(path);
        if (rootLength == path.Length)
        {
            return (RootedDirectoryPath)this;
        }
        path = TsPathUtil.RemoveTrailingDirectorySeparator(path);
        return new RootedDirectoryPath(path[..Math.Max(rootLength, TsPathUtil.LastDirectorySeparator(path))]);
    }

    public (RootedDirectoryPath root, string relative) RootAndRelativePath()
    {
        string path = AsString();
        int rootLength = TsPathUtil.GetRootLength(path);
        return (new RootedDirectoryPath(path[..rootLength]), path[rootLength..]);
    }

    public string BaseName() => TsPathUtil.GetBaseFileNameFromNormalized(AsString());

    public bool IsDynamic() => TsPathUtil.IsDynamicFileName(AsString());

    public (RelativePath path, bool ok) RelativeTo(RootedDirectoryPath directory)
    {
        (string relative, bool ok) = CaseSensitivity.CaseSensitive.TrimContainedPath(directory.AsString(), AsString());
        if (!ok)
        {
            return (default, false);
        }
        return (new RelativePath(relative), true);
    }
}

public readonly partial struct RootedFilePath
{
    public RootedDirectoryPath Directory() => AsPath().Directory();

    public string WithoutRoot()
    {
        string path = AsString();
        return path[TsPathUtil.GetRootLength(path)..];
    }

    public (RootedDirectoryPath root, string relative) RootAndRelativePath() => AsPath().RootAndRelativePath();

    public RootedDirectoryPath DirectoryBefore(int index)
    {
        string path = AsString();
        if (index < TsPathUtil.GetRootLength(path) || index > path.Length || index < path.Length && !TsPathUtil.IsAnyDirectorySeparator(path[index]))
        {
            throw new InvalidOperationException("directory boundary must be at a path separator");
        }
        return new RootedDirectoryPath(path[..index]);
    }

    public string SuffixAfterSeparator(int index)
    {
        string path = AsString();
        if (index < 0 || index >= path.Length || !TsPathUtil.IsAnyDirectorySeparator(path[index]))
        {
            throw new InvalidOperationException("suffix boundary must be at a path separator");
        }
        return path[(index + 1)..];
    }

    /// <summary>
    /// AppendSuffix appends a suffix that cannot change the rooted or normalized
    /// path structure.
    /// </summary>
    public RootedFilePath AppendSuffix(string suffix)
    {
        TsPathUtil.ValidateFileNameSuffix(AsString(), suffix);
        RootedFilePath result = new(AsString() + suffix);
        if (!result.IsEmpty)
        {
            TsPathUtil.RootedPathFromNormalized(result.AsString());
        }
        return result;
    }

    public FileNameStem AsStem() => new(AsString());

    public FileNameStem RemoveFileExtension() => new(TsPathUtil.RemoveFileExtension(AsString()));

    public FileNameStem RemoveExtension(string extension)
    {
        TsPathUtil.ValidateFileExtension(extension);
        if (!AsString().EndsWith(extension, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("file name does not have extension: " + extension);
        }
        return new FileNameStem(TsPathUtil.RemoveExtension(AsString(), extension));
    }

    public RootedFilePath ChangeExtension(string extension)
    {
        TsPathUtil.ValidateFileExtension(extension);
        return TsPathUtil.RootedFilePathFromExtensionMutation(TsPathUtil.ChangeExtension(AsString(), extension));
    }

    public RootedFilePath ChangeFullExtension(string extension)
    {
        TsPathUtil.ValidateFileExtension(extension);
        return TsPathUtil.RootedFilePathFromExtensionMutation(TsPathUtil.ChangeFullExtension(AsString(), extension));
    }

    public RootedFilePath ChangeAnyExtension(string extension, ReadOnlySpan<string> extensions, CaseSensitivity caseSensitivity)
    {
        TsPathUtil.ValidateFileExtension(extension);
        foreach (string candidate in extensions)
        {
            TsPathUtil.ValidateFileExtension(candidate);
        }
        return TsPathUtil.RootedFilePathFromExtensionMutation(TsPathUtil.ChangeAnyExtension(AsString(), extension, extensions, caseSensitivity));
    }
}

public static partial class TsPathUtil
{
    internal static void ValidateFileNameSuffix(string prefix, string suffix)
    {
        if (prefix == "" && suffix != "")
        {
            throw new InvalidOperationException("cannot append a suffix to an empty file name");
        }
        if (ContainsAnyDirectorySeparator(suffix))
        {
            throw new InvalidOperationException("file name suffix must not contain a directory separator");
        }
    }

    internal static void ValidateFileExtension(string extension)
    {
        if (ContainsAnyDirectorySeparator(extension))
        {
            throw new InvalidOperationException("file extension must not contain a directory separator");
        }
    }

    internal static RootedFilePath RootedFilePathFromExtensionMutation(string path)
    {
        string baseName = GetBaseFileNameFromNormalized(path);
        if (baseName is "." or ".." ||
            HasTrailingDirectorySeparator(path) && path.Length > GetRootLength(path))
        {
            throw new InvalidOperationException("file extension change must preserve path normalization");
        }
        return RootedFilePathFromResolved(path);
    }
}

public readonly partial struct RootedFilePath
{
    public string BaseName() => AsPath().BaseName();

    public bool ExtensionIs(string extension) => TsPathUtil.FileExtensionIs(AsString(), extension);

    public bool ExtensionIsOneOf(ReadOnlySpan<string> extensions) => TsPathUtil.FileExtensionIsOneOf(AsString(), extensions);

    public string Extension() => TsPathUtil.TryGetExtensionFromPath(AsString());

    public string AnyExtension(ReadOnlySpan<string> extensions, CaseSensitivity caseSensitivity)
    {
        if (extensions.Length == 0)
        {
            return TsPathUtil.GetAnyExtensionFromNormalizedPath(AsString());
        }
        return TsPathUtil.GetAnyExtensionFromPath(AsString(), extensions, caseSensitivity);
    }

    public string LongestExtension(ReadOnlySpan<string> extensions, CaseSensitivity caseSensitivity) =>
        TsPathUtil.GetLongestExtensionFromPath(AsString(), extensions, caseSensitivity);

    public bool HasExtension() => TsPathUtil.GetBaseFileNameFromNormalized(AsString()).Contains('.');

    public bool HasImplementationTSFileExtension() => TsPathUtil.HasImplementationTSFileExtension(AsString());

    public bool HasTSFileExtension() => TsPathUtil.HasTSFileExtension(AsString());

    public string TryExtractTSExtension() => TsPathUtil.TryExtractTSExtension(AsString());

    public bool HasJSONFileExtension() => TsPathUtil.HasJSONFileExtension(AsString());

    public string DeclarationFileExtension() => TsPathUtil.GetDeclarationFileExtensionFromNormalized(AsString());

    public string DeclarationEmitExtension() => TsPathUtil.GetDeclarationEmitExtensionForPath(AsString());

    public string[] PossibleOriginalInputExtensions() => TsPathUtil.GetPossibleOriginalInputExtensionForExtension(AsString());

    public bool HasJSFileExtension() => TsPathUtil.HasJSFileExtension(AsString());

    public bool IsDynamic() => AsPath().IsDynamic();

    public bool IsDeclarationFile() => TsPathUtil.GetDeclarationFileExtensionFromNormalized(AsString()) != "";

    public string[] Components() => TsPathUtil.GetPathComponents(AsString());

    public int RootLength() => TsPathUtil.GetRootLength(AsString());

    public (RelativePath path, bool ok) RelativeTo(RootedDirectoryPath directory) => AsPath().RelativeTo(directory);

    public (RootedDirectoryPath before, RootedDirectoryPath through, bool ok) SplitAtComponent(string component)
    {
        TsPathUtil.ValidatePathComponent(component, "invalid path component");
        string needle = "/" + component;
        string path = AsString();
        int rootLength = RootLength();
        if (rootLength == 0)
        {
            return (default, default, false);
        }
        for (int offset = rootLength - 1; ;)
        {
            int index = path.AsSpan(offset).IndexOf(needle);
            if (index == -1)
            {
                return (default, default, false);
            }
            index += offset;
            int end = index + needle.Length;
            if (end == path.Length || path[end] == TsPathUtil.DirectorySeparator)
            {
                int beforeEnd = Math.Max(index, rootLength);
                return (new RootedDirectoryPath(path[..beforeEnd]), new RootedDirectoryPath(path[..end]), true);
            }
            offset = end;
        }
    }

    public bool ContainsLowercaseDirectorySequence(string sequence) => AsString().Contains(sequence, StringComparison.Ordinal);
}

public static partial class TsPathUtil
{
    // component == "" || strings.ContainsAny(component, `/\`) || component == "." || component == ".." => panic
    internal static void ValidatePathComponent(string component, string message)
    {
        if (component == "" || ContainsAnyDirectorySeparator(component) || component is "." or "..")
        {
            throw new InvalidOperationException(message);
        }
    }
}

public static partial class CaseSensitivityExtensions
{
    extension(CaseSensitivity c)
    {
        public (RootedDirectoryPath before, RootedDirectoryPath through, bool ok) SplitFilePathAtComponent(RootedFilePath fileName, string component)
        {
            TsPathUtil.ValidatePathComponent(component, "invalid path component");
            string[] components = TsPathUtil.GetPathComponents(fileName.AsString());
            CaseSensitivity effective = c;
            if (TsPathUtil.IsEncodedDynamicFileName(fileName.AsString()))
            {
                effective = CaseSensitivity.CaseSensitive;
            }
            Comparison<string> comparer = effective.GetComparer();
            for (int i = 1; i < components.Length; i++)
            {
                if (comparer(components[i], component) == 0)
                {
                    return (new RootedDirectoryPath(TsPathUtil.GetPathFromPathComponents(components.AsSpan(0, i))),
                        new RootedDirectoryPath(TsPathUtil.GetPathFromPathComponents(components.AsSpan(0, i + 1))),
                        true);
                }
            }
            return (default, default, false);
        }
    }
}

public readonly partial struct RootedFilePath
{
    public (RootedDirectoryPath before, RootedDirectoryPath through, bool ok) SplitAtLastComponent(string component)
    {
        TsPathUtil.ValidatePathComponent(component, "invalid path component");
        string needle = "/" + component;
        string path = AsString();
        for (int end = path.Length; end > 0;)
        {
            int index = path.AsSpan(0, end).LastIndexOf(needle);
            if (index == -1)
            {
                return (default, default, false);
            }
            int componentEnd = index + needle.Length;
            if (index >= RootLength() - 1 && (componentEnd == path.Length || path[componentEnd] == TsPathUtil.DirectorySeparator))
            {
                int beforeEnd = Math.Max(index, RootLength());
                return (new RootedDirectoryPath(path[..beforeEnd]), new RootedDirectoryPath(path[..componentEnd]), true);
            }
            end = index;
        }
        return (default, default, false);
    }

    public int DirectorySeparatorCount() => AsString().AsSpan().Count('/');
}

public static partial class CaseSensitivityExtensions
{
    extension(CaseSensitivity c)
    {
        /// <summary>
        /// CompareFilePaths compares already rooted and normalized file names without
        /// combining or reducing their path components.
        /// </summary>
        public int CompareFilePaths(RootedFilePath a, RootedFilePath b) => c.ComparePaths(a.AsPath(), b.AsPath());

        /// <summary>
        /// ComparePaths compares already rooted and normalized paths without combining
        /// or reducing their path components.
        /// </summary>
        public int ComparePaths(RootedPath a, RootedPath b) => c.CompareRootedText(a.AsString(), b.AsString());

        /// <summary>
        /// CompareFileNameStems compares filename prefixes without interpreting dot
        /// components produced by extension removal as directory traversal.
        /// </summary>
        public int CompareFileNameStems(FileNameStem a, FileNameStem b) => c.CompareRootedText(a.AsString(), b.AsString());

        internal int CompareRootedText(string aString, string bString)
        {
            if (aString == bString)
            {
                return 0;
            }
            if (aString == "")
            {
                return -1;
            }
            if (bString == "")
            {
                return 1;
            }

            if (TsPathUtil.IsEncodedDynamicFileName(aString) || TsPathUtil.IsEncodedDynamicFileName(bString))
            {
                return StringUtil.CompareStringsCaseSensitive(
                    TsPathUtil.CanonicalDynamicURIPath(aString),
                    TsPathUtil.CanonicalDynamicURIPath(bString));
            }
            int aRootLength = TsPathUtil.GetRootLength(aString);
            int bRootLength = TsPathUtil.GetRootLength(bString);
            int result = StringUtil.CompareStringsCaseInsensitive(aString[..aRootLength], bString[..bRootLength]);
            if (result != 0)
            {
                return result;
            }
            return c.GetComparer()(aString[aRootLength..], bString[bRootLength..]);
        }

        public bool ContainsFilePath(RootedDirectoryPath parent, RootedFilePath child) => c.ContainsPath(parent, child.AsPath());

        public bool ContainsPath(RootedDirectoryPath parent, RootedPath child)
        {
            (_, bool ok) = c.TrimContainedPath(parent.AsString(), child.AsString());
            return ok;
        }

        public bool StartsWithDirectory(RootedFilePath fileName, RootedDirectoryPath directory)
        {
            (string relative, bool ok) = c.TrimContainedPath(directory.AsString(), fileName.AsString());
            return ok && relative != "";
        }

        public (RelativePath path, bool ok) RelativeFilePathFromDirectory(RootedDirectoryPath directory, RootedFilePath fileName) =>
            c.RelativePathWithinDirectory(directory, fileName.AsPath());

        public (RelativePath path, bool ok) RelativePathWithinDirectory(RootedDirectoryPath directory, RootedPath path)
        {
            (string relative, bool ok) = c.TrimContainedPath(directory.AsString(), path.AsString());
            if (!ok)
            {
                return (default, false);
            }
            return (new RelativePath(relative), true);
        }

        internal (string relative, bool ok) TrimContainedPath(string parent, string child)
        {
            if (parent == "" || child == "")
            {
                return ("", false);
            }
            CaseSensitivity effective = c;
            int parentRootLength = TsPathUtil.GetRootLength(parent);
            int childRootLength = TsPathUtil.GetRootLength(child);
            ReadOnlySpan<char> parentRoot = parent.AsSpan(0, parentRootLength);
            ReadOnlySpan<char> childRoot = child.AsSpan(0, childRootLength);
            bool dynamic = TsPathUtil.IsEncodedDynamicFileName(parent) || TsPathUtil.IsEncodedDynamicFileName(child);
            if (dynamic)
            {
                parentRoot = TsPathUtil.TrimSuffixSeparator(parentRoot);
                childRoot = TsPathUtil.TrimSuffixSeparator(childRoot);
                effective = CaseSensitivity.CaseSensitive;
            }
            bool rootsEqual = StringUtil.EqualFold(parentRoot, childRoot);
            if (dynamic)
            {
                rootsEqual = parentRoot.SequenceEqual(childRoot);
            }
            if (!rootsEqual)
            {
                return ("", false);
            }
            (string relative, bool ok) = effective.TrimPrefix(child[childRootLength..], parent[parentRootLength..]);
            if (!ok ||
                relative != "" &&
                    !TsPathUtil.HasTrailingDirectorySeparator(parent) &&
                    parent.Length != parentRootLength &&
                    relative[0] != TsPathUtil.DirectorySeparator)
            {
                return ("", false);
            }
            return (relative.StartsWith(TsPathUtil.DirectorySeparator) ? relative[1..] : relative, true);
        }
    }
}

public static partial class TsPathUtil
{
    // strings.TrimSuffix(s, string(DirectorySeparator))
    internal static ReadOnlySpan<char> TrimSuffixSeparator(ReadOnlySpan<char> s) => s.EndsWith(DirectorySeparator) ? s[..^1] : s;

    internal static string TrimSuffixSeparator(string s) => s.EndsWith(DirectorySeparator) ? s[..^1] : s;

    internal static string RelativePathFromNormalizedPaths(string from, string to, CaseSensitivity caseSensitivity)
    {
        if (TryGetRelativePathWithoutComponents(from, to, caseSensitivity) is { } relative)
        {
            return relative;
        }
        string[] fromComponents = PathComponents(from, GetRootLength(from));
        string[] toComponents = PathComponents(to, GetRootLength(to));
        if (IsEncodedDynamicFileName(from) || IsEncodedDynamicFileName(to))
        {
            fromComponents[0] = TrimSuffixSeparator(fromComponents[0]);
            toComponents[0] = TrimSuffixSeparator(toComponents[0]);
            if (fromComponents[0] != toComponents[0])
            {
                return to;
            }
            caseSensitivity = CaseSensitivity.CaseSensitive;
        }
        return GetPathFromPathComponents(GetPathComponentsRelativeToInternal(
            fromComponents,
            toComponents,
            caseSensitivity));
    }
}

public static partial class CaseSensitivityExtensions
{
    extension(CaseSensitivity c)
    {
        /// <summary>
        /// CommonDirectoryOfFiles returns the deepest directory containing every file.
        /// It preserves the spelling of the first file name.
        /// </summary>
        public RootedDirectoryPath CommonDirectoryOfFiles(ReadOnlySpan<RootedFilePath> fileNames)
        {
            // Go keeps commonPathComponents as a re-sliced []string (nil until the first file); here it is an
            // array plus a length. The arrays are owned by this call, so the in-place writes match Go's.
            string[]? commonPathComponents = null;
            int commonLength = 0;
            foreach (RootedFilePath fileName in fileNames)
            {
                string[] pathComponents = TsPathUtil.GetPathComponents(fileName.AsString());
                int pathLength = pathComponents.Length - 1;
                if (commonPathComponents == null)
                {
                    commonPathComponents = pathComponents;
                    commonLength = pathLength;
                    continue;
                }

                int n = Math.Min(commonLength, pathLength);
                CaseSensitivity effectiveCaseSensitivity = c;
                if (TsPathUtil.IsEncodedDynamicFileName(fileName.AsString()) ||
                    TsPathUtil.IsEncodedDynamicFileName(TsPathUtil.GetPathFromPathComponents(commonPathComponents.AsSpan(0, commonLength))))
                {
                    effectiveCaseSensitivity = CaseSensitivity.CaseSensitive;
                    // Go indexes the re-sliced slices here, which panics (index out of range) when either is
                    // empty, e.g. for a root-only file name like "//"; our arrays are longer, so check explicitly.
                    if (commonLength == 0 || pathLength == 0)
                    {
                        throw new IndexOutOfRangeException("index out of range [0] with length 0");
                    }
                    commonPathComponents[0] =TsPathUtil.TrimSuffixSeparator(commonPathComponents[0]);
                    pathComponents[0] = TsPathUtil.TrimSuffixSeparator(pathComponents[0]);
                }
                for (int i = 0; i < n; i++)
                {
                    if (effectiveCaseSensitivity.Canonicalize(commonPathComponents[i]) != effectiveCaseSensitivity.Canonicalize(pathComponents[i]))
                    {
                        if (i == 0)
                        {
                            return default;
                        }
                        commonLength = i;
                        break;
                    }
                }
                if (pathLength < commonLength)
                {
                    commonLength = pathLength;
                }
            }
            if (commonLength == 0)
            {
                return default;
            }
            return new RootedDirectoryPath(TsPathUtil.GetPathFromPathComponents(commonPathComponents.AsSpan(0, commonLength)));
        }
    }
}

public static partial class TsPathUtil
{
    /// <summary>
    /// Go returns <c>nil</c> slices/maps in some cases; those are <c>null</c> here. With a single directory the
    /// input array itself is returned (as Go returns the input slice).
    /// </summary>
    public static (RootedDirectoryPath[]? parents, HashSet<RootedDirectoryPath>? ignored) GetCommonParentDirectories(
        RootedDirectoryPath[] directories,
        int minComponents,
        Func<RootedDirectoryPath, string[]> getComponents,
        CaseSensitivity caseSensitivity)
    {
        if (minComponents < 1)
        {
            throw new InvalidOperationException("minComponents must be at least 1");
        }
        if (directories.Length == 0)
        {
            return (null, null);
        }
        if (directories.Length == 1)
        {
            if (ReducePathComponents(getComponents(directories[0])).Length < minComponents)
            {
                return (null, new HashSet<RootedDirectoryPath> { directories[0] });
            }
            return (directories, null);
        }

        HashSet<RootedDirectoryPath> ignored = [];
        List<string[]> pathComponents = new(directories.Length);
        foreach (RootedDirectoryPath directory in directories)
        {
            string[] components = ReducePathComponents(getComponents(directory));
            if (components.Length < minComponents)
            {
                ignored.Add(directory);
            }
            else
            {
                pathComponents.Add(components);
            }
        }

        List<string[]>? results = GetCommonParentsWorker(pathComponents, minComponents, caseSensitivity);
        int resultCount = results?.Count ?? 0;
        RootedDirectoryPath[] parents = new RootedDirectoryPath[resultCount];
        for (int i = 0; i < resultCount; i++)
        {
            parents[i] = RootedDirectoryPathFromAbsolute(GetPathFromPathComponents(results![i]));
        }
        return (parents, ignored);
    }
}

public readonly partial struct RootedDirectoryPath
{
    public string AsString() => _value ?? "";

    /// <summary>Compare returns the case-sensitive lexical ordering of the normalized path text.</summary>
    public int Compare(RootedDirectoryPath other) => StringUtil.CompareCodePoints(AsString(), other.AsString());

    public RootedPath AsPath() => new(AsString());

    public string BaseName() => AsPath().BaseName();

    public string[] Components() => TsPathUtil.GetPathComponents(AsString());

    public bool ContainsLowercaseDirectorySequence(string sequence) => AsString().Contains(sequence, StringComparison.Ordinal);

    public RootedFilePath ResolveFile(string path)
    {
        if (IsEmpty)
        {
            throw new InvalidOperationException("cannot resolve from an empty directory name");
        }
        if (path == "")
        {
            return (RootedFilePath)this;
        }
        if (TsPathUtil.GetEncodedRootLength(path) == 0 && TsPathUtil.HasURLRoot(AsString()) && path.AsSpan().IndexOfAny('?', '#') >= 0)
        {
            throw new InvalidOperationException("relative URL path must not contain a query or fragment");
        }
        if (TsPathUtil.CanAppendPathWithoutNormalization(path))
        {
            return TsPathUtil.RootedFilePathFromResolved(TsPathUtil.AppendPathToDirectory(this, path));
        }
        if (TsPathUtil.IsNormalizedSlashesRelativePath(path))
        {
            (string resolved, bool ok) = TsPathUtil.AppendPathWithLeadingDotSegments(this, path);
            if (ok)
            {
                return TsPathUtil.RootedFilePathFromResolved(resolved);
            }
            return TsPathUtil.RootedFilePathFromResolved(TsPathUtil.GetNormalizedAbsolutePathFromNormalizedSlashes(TsPathUtil.AppendPathToDirectory(this, path)));
        }
        return TsPathUtil.ToRootedFilePath(path, this);
    }

    public RootedFilePath ResolveRelativeFile(RelativePath path)
    {
        if (IsEmpty)
        {
            throw new InvalidOperationException("cannot resolve from an empty directory name");
        }
        if (path.IsEmpty)
        {
            return (RootedFilePath)this;
        }
        if (TsPathUtil.HasURLRoot(AsString()) && path.AsString().AsSpan().IndexOfAny('?', '#') >= 0)
        {
            throw new InvalidOperationException("relative URL path must not contain a query or fragment");
        }
        if (path.RequiresResolution())
        {
            return TsPathUtil.ToRootedFilePath(path.AsString(), this);
        }
        return TsPathUtil.RootedFilePathFromResolved(TsPathUtil.AppendPathToDirectory(this, path.AsString()));
    }

    /// <summary>
    /// ResolveFileFromNormalizedRelative resolves an already normalized relative
    /// path without revalidating the directory or path.
    /// </summary>
    public RootedFilePath ResolveFileFromNormalizedRelative(string path)
    {
        if (IsEmpty)
        {
            throw new InvalidOperationException("cannot resolve from an empty directory path");
        }
        if (path == "")
        {
            throw new InvalidOperationException("path must not be empty");
        }
        if (TsPathUtil.GetEncodedRootLength(path) == 0 && TsPathUtil.HasURLRoot(AsString()) && path.AsSpan().IndexOfAny('?', '#') >= 0)
        {
            throw new InvalidOperationException("relative URL path must not contain a query or fragment");
        }
        if (TsPathUtil.IsAnyDirectorySeparator(path[0]) || path.Contains('\\') || TsPathUtil.HasRelativePathSegment(path) || TsPathUtil.HasTrailingDirectorySeparator(path))
        {
            throw new InvalidOperationException("path must be relative and normalized: " + path);
        }
        return TsPathUtil.RootedFilePathFromResolved(TsPathUtil.AppendPathToDirectory(this, path));
    }

    public RootedDirectoryPath ResolveRelativeDirectory(RelativePath path) => (RootedDirectoryPath)ResolveRelativeFile(path);

    public RootedDirectoryPath ResolveDirectory(string path)
    {
        if (IsEmpty)
        {
            throw new InvalidOperationException("cannot resolve from an empty directory name");
        }
        if (path == "")
        {
            return this;
        }
        if (TsPathUtil.GetEncodedRootLength(path) == 0 && TsPathUtil.HasURLRoot(AsString()) && path.AsSpan().IndexOfAny('?', '#') >= 0)
        {
            throw new InvalidOperationException("relative URL path must not contain a query or fragment");
        }
        if (TsPathUtil.CanAppendPathWithoutNormalization(path))
        {
            return (RootedDirectoryPath)TsPathUtil.RootedFilePathFromResolved(TsPathUtil.AppendPathToDirectory(this, path));
        }
        if (TsPathUtil.IsNormalizedSlashesRelativePath(path))
        {
            (string resolved, bool ok) = TsPathUtil.AppendPathWithLeadingDotSegments(this, path);
            if (ok)
            {
                return (RootedDirectoryPath)TsPathUtil.RootedFilePathFromResolved(resolved);
            }
            return (RootedDirectoryPath)TsPathUtil.RootedFilePathFromResolved(TsPathUtil.GetNormalizedAbsolutePathFromNormalizedSlashes(TsPathUtil.AppendPathToDirectory(this, path)));
        }
        return TsPathUtil.ToRootedDirectoryPath(path, this);
    }

    /// <summary>
    /// TryResolveDirectory is like ResolveDirectory, but returns false instead of
    /// panicking when path would resolve to a URL with a query or fragment.
    /// </summary>
    public (RootedDirectoryPath path, bool ok) TryResolveDirectory(string path)
    {
        if (TsPathUtil.HasRootedURLSuffix(path) || TsPathUtil.GetEncodedRootLength(path) == 0 && TsPathUtil.HasURLRoot(AsString()) && path.AsSpan().IndexOfAny('?', '#') >= 0)
        {
            return (default, false);
        }
        return (ResolveDirectory(path), true);
    }
}

public static partial class TsPathUtil
{
    internal static RootedFilePath RootedFilePathFromResolved(string path)
    {
        if (HasRootedURLSuffix(path))
        {
            throw new InvalidOperationException("path must not contain a URL query or fragment");
        }
        return new RootedFilePath(path);
    }
}

public readonly partial struct RootedDirectoryPath
{
    public (T result, bool ok) ForEachAncestorDirectory<T>(Func<RootedDirectoryPath, (T result, bool stop)> callback)
    {
        RootedDirectoryPath directory = this;
        while (true)
        {
            (T result, bool stop) = callback(directory);
            if (stop)
            {
                return (result, true);
            }
            RootedDirectoryPath parent = new(TsPathUtil.GetDirectoryPathFromNormalized(directory.AsString()));
            if (parent == directory)
            {
                return (default!, false);
            }
            directory = parent;
        }
    }
}

public static partial class TsPathUtil
{
    /// <summary>
    /// ForEachAncestorDirectoryPathStoppingAtGlobalCache calls callback for
    /// directory and its ancestors while retaining the normalized rooted invariant.
    /// </summary>
    public static T ForEachAncestorDirectoryPathStoppingAtGlobalCache<T>(
        RootedDirectoryPath globalCache,
        RootedDirectoryPath directory,
        Func<RootedDirectoryPath, (T result, bool stop)> callback)
    {
        (T result, _) = directory.ForEachAncestorDirectory(ancestor =>
        {
            (T result, bool stop) = callback(ancestor);
            return (result, stop || ancestor == globalCache);
        });
        return result;
    }

    internal static bool CanAppendPathWithoutNormalization(string path) =>
        IsNormalizedSlashesRelativePath(path) &&
        !HasRelativePathSegment(path) &&
        !HasTrailingDirectorySeparator(path);

    internal static bool IsNormalizedSlashesRelativePath(string path) =>
        path != "" &&
        GetEncodedRootLength(path) == 0 &&
        !path.Contains('\\');

    /// <summary>
    /// appendPathWithLeadingDotSegments resolves paths like "./a/b" or "../../a/b"
    /// by walking up directory before appending, avoiding an intermediate string.
    /// It reports false if path has dot segments beyond its leading ones or
    /// would ascend past the root.
    /// </summary>
    internal static (string path, bool ok) AppendPathWithLeadingDotSegments(RootedDirectoryPath directory, string path)
    {
        string dir = directory.AsString();
        int restStart = 0;
        while (true)
        {
            ReadOnlySpan<char> rest = path.AsSpan(restStart);
            if (rest.StartsWith("./"))
            {
                restStart += 2;
            }
            else if (rest.StartsWith("../"))
            {
                string parent = GetDirectoryPathFromNormalized(dir);
                if (parent == dir)
                {
                    return ("", false);
                }
                dir = parent;
                restStart += 3;
            }
            else
            {
                break;
            }
        }
        if (restStart == 0)
        {
            return ("", false);
        }
        string restPath = path[restStart..];
        if (!CanAppendPathWithoutNormalization(restPath))
        {
            return ("", false);
        }
        return (AppendPathToDirectory(new RootedDirectoryPath(dir), restPath), true);
    }

    internal static string AppendPathToDirectory(RootedDirectoryPath directory, string path)
    {
        if (HasTrailingDirectorySeparator(directory.AsString()))
        {
            return directory.AsString() + path;
        }
        return string.Concat(directory.AsString(), "/", path);
    }

    internal static int LastDirectorySeparator(string path) => path.LastIndexOf(DirectorySeparator);
}
