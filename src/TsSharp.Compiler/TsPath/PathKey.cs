// Ported from TypeScript v7.1.2: tsc/internal/tspath/pathkey.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Diagnostics;
using TsSharp.Core;

namespace TsSharp.TsPath;

/// <summary>
/// PathKey is a canonical key for a rooted, normalized path under a
/// caller-selected CaseSensitivity. Keys are comparable only when they use the
/// same CaseSensitivity. A PathKey is for comparison and lookup, and must not be
/// used as a RootedPath because canonicalization may have changed its casing.
/// The zero value is a valid sentinel. PathKey does not assert that the path
/// exists. (Go: <c>type PathKey string</c>; see the design note in RootedPath.cs. Use it directly as a
/// Dictionary/HashSet key: equality and hashing are ordinal and allocation-free.)
/// </summary>
[DebuggerDisplay("{AsString(),nq}")]
public readonly struct PathKey : IEquatable<PathKey>, IComparable<PathKey>
{
    private readonly string? _value;

    internal PathKey(string? value) => _value = value;

    /// <summary>Go: <c>PathKey(s)</c> (unchecked conversion; see <see cref="TsPathUtil.PathKeyFromCanonical"/>).</summary>
    public static explicit operator PathKey(string? value) => new(value);

    /// <summary>Go: <c>string(p)</c>.</summary>
    public static explicit operator string(PathKey path) => path.AsString();

    /// <summary>Go: <c>p == ""</c>.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    public bool Equals(PathKey other) => string.Equals(AsString(), other.AsString());

    public override bool Equals(object? obj) => obj is PathKey other && Equals(other);

    public override int GetHashCode() => StringUtil.HashPath(AsString());

    public static bool operator ==(PathKey left, PathKey right) => left.Equals(right);

    public static bool operator !=(PathKey left, PathKey right) => !left.Equals(right);

    /// <summary>Go's <c>&lt;</c> on the underlying string (code point order).</summary>
    public int CompareTo(PathKey other) => StringUtil.CompareCodePoints(AsString(), other.AsString());

    public override string ToString() => AsString();

    public string AsString() => _value ?? "";

    /// <summary>
    /// Parent returns the lexical parent key. Root keys are fixed points, while the
    /// parent of a single-component relative key is the empty key.
    /// </summary>
    public PathKey Parent() => new(TsPathUtil.GetDirectoryPathFromNormalized(AsString()));

    public PathKey RemoveTrailingDirectorySeparator() => new(TsPathUtil.RemoveTrailingDirectorySeparator(AsString()));

    public string Extension() => TsPathUtil.TryGetExtensionFromPath(AsString());

    public bool ExtensionIsOneOf(ReadOnlySpan<string> extensions) => TsPathUtil.FileExtensionIsOneOf(AsString(), extensions);

    public bool HasJSFileExtension() => TsPathUtil.HasJSFileExtension(AsString());

    public string BaseName() => TsPathUtil.GetBaseFileNameFromNormalized(AsString());

    public bool IsDynamic() => TsPathUtil.IsDynamicFileName(AsString());

    public PathKey CaseInsensitiveKey()
    {
        if (TsPathUtil.IsEncodedDynamicFileName(AsString()))
        {
            return this;
        }
        return new PathKey(TsPathUtil.ToFileNameLowerCase(AsString()));
    }

    /// <summary>AppendCanonicalComponent appends an already canonical path component.</summary>
    public PathKey AppendCanonicalComponent(string component)
    {
        if (IsEmpty)
        {
            throw new InvalidOperationException("cannot append a component to an empty path key");
        }
        TsPathUtil.ValidatePathComponent(component, "invalid canonical path component");
        string result;
        if (TsPathUtil.HasTrailingDirectorySeparator(AsString()))
        {
            result = AsString() + component;
        }
        else
        {
            result = string.Concat(AsString(), "/", component);
        }
        return TsPathUtil.PathKeyFromCanonical(result);
    }

    /// <summary>
    /// AppendCanonicalSuffix appends a suffix that is already canonical under the
    /// CaseSensitivity used to construct p.
    /// </summary>
    public PathKey AppendCanonicalSuffix(string suffix)
    {
        if (IsEmpty && suffix != "")
        {
            throw new InvalidOperationException("cannot append a suffix to an empty path key");
        }
        if (TsPathUtil.ContainsAnyDirectorySeparator(suffix))
        {
            throw new InvalidOperationException("path suffix must not contain a directory separator");
        }
        return TsPathUtil.PathKeyFromCanonical(AsString() + suffix);
    }

    /// <summary>
    /// ReplaceCanonicalExtension replaces the suffix oldExt, which p must end with,
    /// with newExt. newExt must already be canonical under the CaseSensitivity used
    /// to construct p.
    /// </summary>
    public PathKey ReplaceCanonicalExtension(string oldExt, string newExt)
    {
        string p = AsString();
        if (!p.EndsWith(oldExt, StringComparison.Ordinal) || oldExt.Length == p.Length)
        {
            throw new InvalidOperationException("path key must end with the extension being replaced");
        }
        if (TsPathUtil.ContainsAnyDirectorySeparator(newExt))
        {
            throw new InvalidOperationException("extension must not contain a directory separator");
        }
        return new PathKey(p[..^oldExt.Length] + newExt);
    }

    /// <summary>
    /// SplitAtCanonicalComponent finds component and returns the path before it and
    /// the path through it. Both results retain the key's canonical casing.
    /// </summary>
    public (PathKey before, PathKey through, bool ok) SplitAtCanonicalComponent(string component)
    {
        TsPathUtil.ValidatePathComponent(component, "invalid canonical path component");
        string needle = "/" + component;
        string path = AsString();
        int rootLength = TsPathUtil.GetRootLength(path);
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
                return (new PathKey(path[..beforeEnd]), new PathKey(path[..end]), true);
            }
            offset = end;
        }
    }

    /// <summary>
    /// ContainsLowercaseDirectorySequence checks a slash-delimited lowercase
    /// component sequence that includes both its leading and trailing separators.
    /// </summary>
    public bool ContainsLowercaseDirectorySequence(string sequence) => AsString().Contains(sequence, StringComparison.Ordinal);

    /// <summary>
    /// ContainsPath checks whether child is contained within or equal to p.
    /// Both keys must have been created with the same CaseSensitivity.
    /// </summary>
    public bool ContainsPath(PathKey child)
    {
        if (IsEmpty)
        {
            return false;
        }
        string parent = AsString();
        string childText = child.AsString();
        int parentRootLength = TsPathUtil.GetRootLength(parent);
        int childRootLength = TsPathUtil.GetRootLength(childText);
        ReadOnlySpan<char> parentRoot = parent.AsSpan(0, parentRootLength);
        ReadOnlySpan<char> childRoot = childText.AsSpan(0, childRootLength);
        bool dynamic = TsPathUtil.IsEncodedDynamicFileName(parent) || TsPathUtil.IsEncodedDynamicFileName(childText);
        if (dynamic)
        {
            parentRoot = TsPathUtil.TrimSuffixSeparator(parentRoot);
            childRoot = TsPathUtil.TrimSuffixSeparator(childRoot);
        }
        bool rootsEqual = StringUtil.EqualFold(parentRoot, childRoot);
        if (dynamic)
        {
            rootsEqual = parentRoot.SequenceEqual(childRoot);
        }
        if (!rootsEqual)
        {
            return false;
        }
        ReadOnlySpan<char> parentRest = parent.AsSpan(parentRootLength);
        ReadOnlySpan<char> childRest = childText.AsSpan(childRootLength);
        return parentRest.SequenceEqual(childRest) ||
            childRest.Length > parentRest.Length &&
                childRest.StartsWith(parentRest) &&
                (parentRest.IsEmpty || parentRest[^1] == '/' || childRest[parentRest.Length] == '/');
    }

    /// <summary>ForEachAncestorDirectory calls callback for p and each of its ancestors.</summary>
    public (T result, bool ok) ForEachAncestorDirectory<T>(Func<PathKey, (T result, bool stop)> callback)
    {
        PathKey p = this;
        while (true)
        {
            (T result, bool stop) = callback(p);
            if (stop)
            {
                return (result, true);
            }
            PathKey parent = p.Parent();
            if (parent == p)
            {
                return (default!, false);
            }
            p = parent;
        }
    }
}

public static partial class TsPathUtil
{
    /// <summary>
    /// PathKeyFromCanonical constructs a PathKey from text whose CaseSensitivity has
    /// already been applied. It validates that a non-empty path is rooted and
    /// normalized; the empty path is accepted as the sentinel value.
    /// </summary>
    public static PathKey PathKeyFromCanonical(string path)
    {
        (PathKey result, bool ok) = TryPathKeyFromCanonical(path);
        if (!ok)
        {
            throw new InvalidOperationException("path must be normalized");
        }
        return result;
    }

    /// <summary>
    /// TryPathKeyFromCanonical constructs a PathKey from text whose CaseSensitivity
    /// has already been applied. It validates that a non-empty path is rooted and
    /// normalized; the empty path is accepted as the sentinel value.
    /// </summary>
    public static (PathKey key, bool ok) TryPathKeyFromCanonical(string path)
    {
        if (path == "")
        {
            return (default, true);
        }
        (_, bool ok) = TryRootedPathFromNormalized(path);
        if (!ok)
        {
            return (default, false);
        }
        return (new PathKey(path), true);
    }
}

public static partial class CaseSensitivityExtensions
{
    extension(CaseSensitivity c)
    {
        /// <summary>
        /// PathKey returns the canonical key for an already rooted, normalized path
        /// under c.
        /// </summary>
        public PathKey PathKey(RootedPath path)
        {
            if (TsPathUtil.IsEncodedDynamicFileName(path.AsString()))
            {
                return new PathKey(TsPathUtil.CanonicalDynamicURIPath(path.AsString()));
            }
            return new PathKey(c.Canonicalize(path.AsString()));
        }
    }
}
