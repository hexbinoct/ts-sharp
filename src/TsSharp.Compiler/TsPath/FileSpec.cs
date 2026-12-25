// Ported from TypeScript v7.1.2: tsc/internal/tspath/file_spec.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Diagnostics;
using TsSharp.Core;

namespace TsSharp.TsPath;

/// <summary>
/// FileSpec is a file name as written in a configuration file.
/// It may be relative and may contain ${configDir}. (Go: <c>type FileSpec string</c>; see the design note in
/// RootedPath.cs.)
/// </summary>
[DebuggerDisplay("{AsString(),nq}")]
public readonly struct FileSpec : IEquatable<FileSpec>, IComparable<FileSpec>
{
    private readonly string? _value;

    internal FileSpec(string? value) => _value = value;

    /// <summary>Go: <c>FileSpec(s)</c>.</summary>
    public static explicit operator FileSpec(string? value) => new(value);

    /// <summary>Go: <c>string(s)</c>.</summary>
    public static explicit operator string(FileSpec spec) => spec.AsString();

    /// <summary>Go: <c>s == ""</c>.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    public bool Equals(FileSpec other) => string.Equals(AsString(), other.AsString());

    public override bool Equals(object? obj) => obj is FileSpec other && Equals(other);

    public override int GetHashCode() => StringUtil.HashPath(AsString());

    public static bool operator ==(FileSpec left, FileSpec right) => left.Equals(right);

    public static bool operator !=(FileSpec left, FileSpec right) => !left.Equals(right);

    /// <summary>Go's <c>&lt;</c> on the underlying string (code point order).</summary>
    public int CompareTo(FileSpec other) => StringUtil.CompareCodePoints(AsString(), other.AsString());

    public override string ToString() => AsString();

    public string AsString() => _value ?? "";
}

/// <summary>
/// PathPattern is an include or exclude pattern as written in configuration.
/// It may be relative, rooted, or contain wildcards and ${configDir}. (Go: <c>type PathPattern string</c>.)
/// </summary>
[DebuggerDisplay("{AsString(),nq}")]
public readonly struct PathPattern : IEquatable<PathPattern>, IComparable<PathPattern>
{
    private readonly string? _value;

    internal PathPattern(string? value) => _value = value;

    /// <summary>Go: <c>PathPattern(s)</c>.</summary>
    public static explicit operator PathPattern(string? value) => new(value);

    /// <summary>Go: <c>string(p)</c>.</summary>
    public static explicit operator string(PathPattern pattern) => pattern.AsString();

    /// <summary>Go: <c>p == ""</c>.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    public bool Equals(PathPattern other) => string.Equals(AsString(), other.AsString());

    public override bool Equals(object? obj) => obj is PathPattern other && Equals(other);

    public override int GetHashCode() => StringUtil.HashPath(AsString());

    public static bool operator ==(PathPattern left, PathPattern right) => left.Equals(right);

    public static bool operator !=(PathPattern left, PathPattern right) => !left.Equals(right);

    /// <summary>Go's <c>&lt;</c> on the underlying string (code point order).</summary>
    public int CompareTo(PathPattern other) => StringUtil.CompareCodePoints(AsString(), other.AsString());

    public override string ToString() => AsString();

    public string AsString() => _value ?? "";
}

public static partial class TsPathUtil
{
    public static FileSpec ToFileSpec(string value) => new(value);

    public static PathPattern ToPathPattern(string value) => new(value);
}
