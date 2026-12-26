// Ported from TypeScript v7.1.2: tsc/internal/tspath/module_specifier.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Diagnostics;
using TsSharp.Core;

namespace TsSharp.TsPath;

/// <summary>
/// ModuleSpecifier is source text that identifies a module. It is a semantic tag,
/// not a filesystem path invariant, and is intentionally outside the typed-path
/// conversion lattice described in doc.go. (Go: <c>type ModuleSpecifier string</c>; see the design note in
/// RootedPath.cs.)
/// </summary>
[DebuggerDisplay("{AsString(),nq}")]
public readonly partial struct ModuleSpecifier : IEquatable<ModuleSpecifier>, IComparable<ModuleSpecifier>
{
    private readonly string? _value;

    internal ModuleSpecifier(string? value) => _value = value;

    /// <summary>Go: <c>ModuleSpecifier(s)</c> (unchecked conversion; same as <see cref="TsPathUtil.ToModuleSpecifier"/>).</summary>
    public static explicit operator ModuleSpecifier(string? value) => new(value);

    /// <summary>Go: <c>string(s)</c>.</summary>
    public static explicit operator string(ModuleSpecifier specifier) => specifier.AsString();

    /// <summary>Go: <c>s == ""</c>.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    public bool Equals(ModuleSpecifier other) => string.Equals(AsString(), other.AsString());

    public override bool Equals(object? obj) => obj is ModuleSpecifier other && Equals(other);

    public override int GetHashCode() => StringUtil.HashPath(AsString());

    public static bool operator ==(ModuleSpecifier left, ModuleSpecifier right) => left.Equals(right);

    public static bool operator !=(ModuleSpecifier left, ModuleSpecifier right) => !left.Equals(right);

    /// <summary>Go's <c>&lt;</c> on the underlying string (code point order).</summary>
    public int CompareTo(ModuleSpecifier other) => StringUtil.CompareCodePoints(AsString(), other.AsString());

    public override string ToString() => AsString();

    public string AsString() => _value ?? "";

    public bool IsAbsolute() => TsPathUtil.PathIsAbsolute(AsString());

    public bool IsRelative() => TsPathUtil.PathIsRelative(AsString());

    public bool Contains(string substring) => AsString().Contains(substring, StringComparison.Ordinal);

    public ModuleSpecifier Resolve(params ReadOnlySpan<string> parts) =>
        new(TsPathUtil.ResolvePathWithoutTrailingDirectorySeparator(AsString(), parts));

    public ModuleSpecifier ResolveRelative(RelativePath path) => Resolve(path.AsString());

    public ModuleSpecifier CombineRelative(RelativePath path) => new(TsPathUtil.CombinePaths(AsString(), path.AsString()));

    public ModuleSpecifier RemoveFileExtension() => new(TsPathUtil.RemoveFileExtension(AsString()));
}

public static partial class TsPathUtil
{
    public static ModuleSpecifier ToModuleSpecifier(string specifier) => new(specifier);
}
