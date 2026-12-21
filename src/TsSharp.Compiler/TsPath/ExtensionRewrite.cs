// Ported from TypeScript v7.1.2: tsc/internal/tspath/extensionrewrite.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;

namespace TsSharp.TsPath;

/// <summary>
/// Go: <c>type ExtensionRewrite struct { Source, Target string; Runtime bool }</c>. A value type, like the Go struct;
/// <c>default</c> has empty (never null) strings, matching Go's zero value.
/// </summary>
public readonly struct ExtensionRewrite : IEquatable<ExtensionRewrite>
{
    public ExtensionRewrite(string source, string target, bool runtime = false)
    {
        Source = source;
        Target = target;
        Runtime = runtime;
    }

    public string Source { get => field ?? ""; init; }

    public string Target { get => field ?? ""; init; }

    /// <summary>Runtime permits this rewrite in helpers for non-literal imports.</summary>
    public bool Runtime { get; init; }

    public bool Equals(ExtensionRewrite other) => Source == other.Source && Target == other.Target && Runtime == other.Runtime;

    public override bool Equals(object? obj) => obj is ExtensionRewrite other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Source, Target, Runtime);

    public static bool operator ==(ExtensionRewrite left, ExtensionRewrite right) => left.Equals(right);

    public static bool operator !=(ExtensionRewrite left, ExtensionRewrite right) => !left.Equals(right);

    public override string ToString() => $"{{{Source} {Target} {(Runtime ? "true" : "false")}}}";

    internal bool IsIdentity(CaseSensitivity caseSensitivity) => caseSensitivity.GetEqualityComparer()(Source, Target);
}

public static partial class TsPathUtil
{
    public static bool HasRuntimeExtensionRewrites(ReadOnlySpan<ExtensionRewrite> rewrites)
    {
        foreach (ExtensionRewrite rewrite in rewrites)
        {
            if (rewrite.Runtime && rewrite.Source != rewrite.Target)
            {
                return true;
            }
        }
        return false;
    }

    // UTF16: lengths are UTF-16 lengths. For ASCII extensions (all real ones) this is Go's byte-length logic; a
    // non-ASCII Source could win or lose the "longest" tie-break differently than in Go.
    internal static (ExtensionRewrite rewrite, bool ok) GetExtensionRewrite(string path, ReadOnlySpan<ExtensionRewrite> rewrites, CaseSensitivity caseSensitivity)
    {
        ExtensionRewrite best = default;
        Func<string, string, bool> equal = caseSensitivity.GetEqualityComparer();
        foreach (ExtensionRewrite rewrite in rewrites)
        {
            if (rewrite.Source.Length <= best.Source.Length || path.Length <= rewrite.Source.Length)
            {
                continue;
            }
            if (equal(path[^rewrite.Source.Length..], rewrite.Source))
            {
                best = rewrite;
            }
        }
        return (best, best.Source != "");
    }
}

public readonly partial struct RootedFilePath
{
    public (ExtensionRewrite rewrite, bool ok) GetExtensionRewrite(ReadOnlySpan<ExtensionRewrite> rewrites, CaseSensitivity caseSensitivity) =>
        TsPathUtil.GetExtensionRewrite(AsString(), rewrites, caseSensitivity);

    public (RootedFilePath path, bool changed) RewriteExtension(ReadOnlySpan<ExtensionRewrite> rewrites, CaseSensitivity caseSensitivity)
    {
        (ExtensionRewrite rewrite, bool ok) = GetExtensionRewrite(rewrites, caseSensitivity);
        if (!ok || rewrite.IsIdentity(caseSensitivity))
        {
            return (this, false);
        }
        string suffix = AsString()[^rewrite.Source.Length..];
        return (RemoveExtension(suffix).AppendSuffix(rewrite.Target), true);
    }
}

public readonly partial struct ModuleSpecifier
{
    public (ModuleSpecifier specifier, bool changed) RewriteExtension(ReadOnlySpan<ExtensionRewrite> rewrites, CaseSensitivity caseSensitivity)
    {
        (ExtensionRewrite rewrite, bool ok) = TsPathUtil.GetExtensionRewrite(AsString(), rewrites, caseSensitivity);
        if (!ok || rewrite.IsIdentity(caseSensitivity))
        {
            return (this, false);
        }
        return (TsPathUtil.ToModuleSpecifier(AsString()[..^rewrite.Source.Length] + rewrite.Target), true);
    }

    public bool ShouldRewriteExtension(ReadOnlySpan<ExtensionRewrite> rewrites, CaseSensitivity caseSensitivity)
    {
        if (!IsRelative() || TsPathUtil.IsDeclarationFileName(AsString()))
        {
            return false;
        }
        (ExtensionRewrite rewrite, bool ok) = TsPathUtil.GetExtensionRewrite(AsString(), rewrites, caseSensitivity);
        if (ok)
        {
            return !rewrite.IsIdentity(caseSensitivity);
        }
        return TsPathUtil.HasTSFileExtension(AsString());
    }
}
