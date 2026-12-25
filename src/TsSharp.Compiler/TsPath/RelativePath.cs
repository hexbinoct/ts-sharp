// Ported from TypeScript v7.1.2: tsc/internal/tspath/relative_path.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Diagnostics;
using TsSharp.Core;

namespace TsSharp.TsPath;

/// <summary>
/// RelativePath is a slash-normalized, lexically normalized path without a
/// root. Leading parent components and a trailing directory separator are
/// permitted. Its zero value is a valid sentinel. (Go: <c>type RelativePath string</c>; see the design note in
/// RootedPath.cs.)
/// </summary>
[DebuggerDisplay("{AsString(),nq}")]
public readonly struct RelativePath : IEquatable<RelativePath>, IComparable<RelativePath>
{
    private readonly string? _value;

    internal RelativePath(string? value) => _value = value;

    /// <summary>Go: <c>RelativePath(s)</c> (unchecked conversion).</summary>
    public static explicit operator RelativePath(string? value) => new(value);

    /// <summary>Go: <c>string(p)</c>.</summary>
    public static explicit operator string(RelativePath path) => path.AsString();

    /// <summary>Go: <c>p == ""</c>.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    public bool Equals(RelativePath other) => string.Equals(AsString(), other.AsString());

    public override bool Equals(object? obj) => obj is RelativePath other && Equals(other);

    public override int GetHashCode() => StringUtil.HashPath(AsString());

    public static bool operator ==(RelativePath left, RelativePath right) => left.Equals(right);

    public static bool operator !=(RelativePath left, RelativePath right) => !left.Equals(right);

    /// <summary>Go's <c>&lt;</c> on the underlying string (code point order).</summary>
    public int CompareTo(RelativePath other) => StringUtil.CompareCodePoints(AsString(), other.AsString());

    public override string ToString() => AsString();

    public string AsString() => _value ?? "";

    public ModuleSpecifier AsModuleSpecifier() => new(TsPathUtil.EnsurePathIsNonModuleName(AsString()));

    public RelativePath ChangeExtension(string extension)
    {
        TsPathUtil.ValidateFileExtension(extension);
        return new RelativePath(TsPathUtil.ChangeExtension(AsString(), extension));
    }

    public string BaseName() => TsPathUtil.GetBaseFileNameFromNormalized(AsString());

    public bool IsParentRelative() => AsString() == ".." || AsString().StartsWith("../", StringComparison.Ordinal);

    public bool HasTrailingDirectorySeparator() => TsPathUtil.HasTrailingDirectorySeparator(AsString());

    public RelativePath WithoutTrailingDirectorySeparator()
    {
        if (!HasTrailingDirectorySeparator())
        {
            return this;
        }
        return new RelativePath(TsPathUtil.RemoveTrailingDirectorySeparator(AsString()));
    }

    public RelativePath WithTrailingDirectorySeparator()
    {
        if (IsEmpty || HasTrailingDirectorySeparator())
        {
            return this;
        }
        return new RelativePath(AsString() + "/");
    }

    internal bool RequiresResolution() => IsParentRelative() || TsPathUtil.HasTrailingDirectorySeparator(AsString());
}

public static partial class TsPathUtil
{
    /// <summary>ToRelativePath normalizes a path that is known to be relative.</summary>
    public static RelativePath ToRelativePath(string path)
    {
        if (GetEncodedRootLength(path) != 0)
        {
            throw new InvalidOperationException("relative path must not be rooted");
        }
        return new RelativePath(NormalizePath(path));
    }

    /// <summary>
    /// RelativePathFromNormalized creates a RelativePath from a value already known
    /// to be relative and normalized.
    /// </summary>
    public static RelativePath RelativePathFromNormalized(string path)
    {
        if (GetEncodedRootLength(path) != 0 || NormalizePath(path) != path)
        {
            throw new InvalidOperationException("relative path must be relative and normalized: " + path);
        }
        return new RelativePath(path);
    }
}

public static partial class CaseSensitivityExtensions
{
    extension(CaseSensitivity c)
    {
        public RelativePath CanonicalRelativePath(RelativePath path) => new(c.Canonicalize(path.AsString()));

        /// <summary>
        /// RelativePathFromDirectory returns the normalized path from directory to
        /// fileName. It returns false when the paths have different roots.
        /// </summary>
        public (RelativePath path, bool ok) RelativePathFromDirectory(RootedDirectoryPath directory, RootedFilePath fileName) =>
            c.RelativePathFromPath(directory, fileName.AsPath());

        /// <summary>
        /// RelativePathFromPath returns the normalized path from directory to path.
        /// It returns false when the paths have different roots.
        /// </summary>
        public (RelativePath path, bool ok) RelativePathFromPath(RootedDirectoryPath directory, RootedPath rootedPath)
        {
            string path = TsPathUtil.RelativePathFromNormalizedPaths(directory.AsString(), rootedPath.AsString(), c);
            if (TsPathUtil.GetEncodedRootLength(path) != 0)
            {
                return (default, false);
            }
            return (new RelativePath(path), true);
        }

        public (RelativePath path, bool ok) RelativePathFromFile(RootedFilePath from, RootedFilePath to) =>
            c.RelativePathFromFileToPath(from, to.AsPath());

        public (RelativePath path, bool ok) RelativePathFromFileToPath(RootedFilePath from, RootedPath to) =>
            c.RelativePathFromPath(from.Directory(), to);

        public RelativePath RelativePathFromRelativeDirectory(RelativePath directory, RelativePath fileName) =>
            new(TsPathUtil.RelativePathFromNormalizedPaths(directory.AsString(), fileName.AsString(), c));
    }
}
