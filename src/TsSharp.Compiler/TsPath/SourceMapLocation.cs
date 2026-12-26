// Ported from TypeScript v7.1.2: tsc/internal/tspath/source_map_location.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TsSharp.Core;

namespace TsSharp.TsPath;

/// <summary>
/// SourceMapLocation is a slash-normalized source-map location. It may be relative,
/// rooted, or URL-like; the zero value means no map root was specified. (Go: <c>type SourceMapLocation string</c>
/// with TextMarshaler/TextUnmarshaler; JSON goes through <see cref="SourceMapLocationJsonConverter"/>.)
/// </summary>
[DebuggerDisplay("{AsString(),nq}")]
[JsonConverter(typeof(SourceMapLocationJsonConverter))]
public readonly struct SourceMapLocation : IEquatable<SourceMapLocation>, IComparable<SourceMapLocation>
{
    private readonly string? _value;

    internal SourceMapLocation(string? value) => _value = value;

    /// <summary>Go: <c>SourceMapLocation(s)</c> (unchecked; see <see cref="TsPathUtil.ToSourceMapLocation"/>).</summary>
    public static explicit operator SourceMapLocation(string? value) => new(value);

    /// <summary>Go: <c>string(r)</c>.</summary>
    public static explicit operator string(SourceMapLocation location) => location.AsString();

    /// <summary>Go: <c>r == ""</c>.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    public bool Equals(SourceMapLocation other) => string.Equals(AsString(), other.AsString());

    public override bool Equals(object? obj) => obj is SourceMapLocation other && Equals(other);

    public override int GetHashCode() => StringUtil.HashPath(AsString());

    public static bool operator ==(SourceMapLocation left, SourceMapLocation right) => left.Equals(right);

    public static bool operator !=(SourceMapLocation left, SourceMapLocation right) => !left.Equals(right);

    /// <summary>Go's <c>&lt;</c> on the underlying string (code point order).</summary>
    public int CompareTo(SourceMapLocation other) => StringUtil.CompareCodePoints(AsString(), other.AsString());

    public override string ToString() => AsString();

    /// <summary>Go: <c>func (r *SourceMapLocation) UnmarshalText(text []byte) error</c> (returns the new value).</summary>
    public static SourceMapLocation UnmarshalText(ReadOnlySpan<byte> text) =>
        TsPathUtil.ToSourceMapLocation(Encoding.UTF8.GetString(text));

    /// <summary>Go: <c>func (r SourceMapLocation) MarshalText() ([]byte, error)</c>.</summary>
    public byte[] MarshalText() => Encoding.UTF8.GetBytes(AsString());

    public string AsString() => _value ?? "";

    public bool IsRelative() => TsPathUtil.GetRootLength(AsString()) == 0;

    public RootedDirectoryPath ResolveDirectory(RootedDirectoryPath relativeBase, RootedDirectoryPath currentDirectory)
    {
        if (IsEmpty)
        {
            throw new InvalidOperationException("cannot resolve an empty source map root");
        }
        if (IsRelative())
        {
            return relativeBase.ResolveDirectory(AsString());
        }
        return TsPathUtil.ToRootedDirectoryPath(AsString(), currentDirectory);
    }
}

/// <summary>
/// JSON (de)serialization of <see cref="SourceMapLocation"/> as a string, normalizing slashes on read
/// (Go's encoding.TextUnmarshaler behaviour).
/// </summary>
public sealed class SourceMapLocationJsonConverter : JsonConverter<SourceMapLocation>
{
    public override SourceMapLocation Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        TsPathUtil.ToSourceMapLocation(reader.GetString() ?? "");

    public override void Write(Utf8JsonWriter writer, SourceMapLocation value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.AsString());
}

public static partial class TsPathUtil
{
    public static SourceMapLocation ToSourceMapLocation(string path) => new(NormalizeSlashes(path));
}
