// Ported from TypeScript v7.1.2: tsc/internal/project/project.go (the identifiers)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Globalization;
using TsSharp.LanguageServices.AutoImport;
using TsSharp.TsPath;

namespace TsSharp.Projects;

/// <summary>
/// Names a project of a session: the canonical path of the config file of a configured project, or a name that no file has.
/// </summary>
public readonly record struct ID(string Value) : ProjectID
{
    internal const string InferredProjectName = "/dev/null/inferred"; // lowercase so canonicalization is a no-op regardless of case sensitivity
    internal const string SyntheticProjectPrefix = "/dev/null/synthetic/";

    public static readonly ID InferredProject = new(InferredProjectName);

    public bool IsEmpty => string.IsNullOrEmpty(Value);

    public string String() => Value ?? "";

    public override string ToString() => Value ?? "";

    public bool IsInferred() => Value == InferredProjectName;

    public (ConfiguredProjectID id, bool ok) Configured() =>
        TsPathUtil.TryPathKeyFromCanonical(String()) is (var value, true) ? ConfiguredProjectID.Parse(value) : default;

    public (SyntheticProjectID id, bool ok) Synthetic() => SyntheticProjectID.Parse(String());
}

/// <summary>Identifies a project's lifetime across snapshot clones.</summary>
public readonly record struct Handle(ulong Value);

public readonly record struct ConfiguredProjectID
{
    private readonly PathKey pathKey;

    private ConfiguredProjectID(PathKey pathKey) => this.pathKey = pathKey;

    public PathKey PathKey() => pathKey;

    public override string ToString() => pathKey.AsString();

    public ID AsID() => new(pathKey.AsString());

    public static (ConfiguredProjectID id, bool ok) Parse(PathKey value)
    {
        var id = new ID(value.AsString());
        return id.IsEmpty || id.IsInferred() || id.Synthetic().ok ? default : (new ConfiguredProjectID(value), true);
    }

    public static ConfiguredProjectID FromPathKey(PathKey value) =>
        Parse(value) is (var id, true) ? id : throw new InvalidOperationException($"invalid configured project ID: {value}");
}

public readonly record struct SyntheticProjectID
{
    private readonly string value;

    public SyntheticProjectID(int id)
    {
        if (id <= 0) throw new InvalidOperationException($"invalid synthetic project ID: {id}");
        value = ID.SyntheticProjectPrefix + id.ToString(CultureInfo.InvariantCulture);
    }

    public override string ToString() => value ?? "";

    public ID AsID() => new(ToString());

    public static (SyntheticProjectID id, bool ok) Parse(string value)
    {
        if (!value.StartsWith(ID.SyntheticProjectPrefix, StringComparison.Ordinal)) return default;
        ReadOnlySpan<char> suffix = value.AsSpan(ID.SyntheticProjectPrefix.Length);
        return int.TryParse(suffix, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int id) && id > 0 ? (new SyntheticProjectID(id), true) : default;
    }
}
