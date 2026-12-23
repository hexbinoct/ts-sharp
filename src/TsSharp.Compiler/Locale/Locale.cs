// Ported from TypeScript v7.1.2: tsc/internal/locale/locale.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
// Namespace: Go package `locale` maps to TsSharp.Localization (NOT TsSharp.Locale), so that the struct `Locale` can be
// used unqualified inside TsSharp.* namespaces.
using System;
using TsSharp.Core;
using TsSharp.XTextLanguage;

namespace TsSharp.Localization;

/// <summary>
/// Go: <c>type Locale language.Tag</c>. The default value (<see cref="Default"/>) is the undetermined tag (Go: the
/// zero <c>language.Tag</c> == <c>language.Und</c>).
/// </summary>
public readonly struct Locale : IEquatable<Locale>
{
    private readonly LanguageTag _tag;

    internal Locale(LanguageTag tag) => _tag = tag;

    // Go: var Default Locale
    public static Locale Default => default;

    /// <summary>Go: <c>language.Tag(l)</c>.</summary>
    internal LanguageTag Tag => _tag;

    // Go: func (l Locale) String() string — "" for Default, otherwise language.Tag(l).String().
    public override string ToString() => this == Default ? "" : _tag.ToString();

    public bool Equals(Locale other) => _tag.Equals(other._tag);
    public override bool Equals(object? obj) => obj is Locale other && Equals(other);
    public override int GetHashCode() => _tag.GetHashCode();
    public static bool operator ==(Locale left, Locale right) => left.Equals(right);
    public static bool operator !=(Locale left, Locale right) => !left.Equals(right);
}

public static partial class LocaleUtil
{
    private static readonly object contextKey = new();

    public static Context WithLocale(Context ctx, Locale locale) => Context.WithValue(ctx, contextKey, locale);

    public static Locale FromContext(Context ctx) => ctx.Value(contextKey) is Locale locale ? locale : default;

    public static bool HasLocale(Context ctx) => ctx.Value(contextKey) is Locale;

    /// <summary>
    /// Go: <c>func Parse(localeStr string) (locale Locale, ok bool)</c> = <c>language.Parse</c> (Default
    /// canonicalization, golang.org/x/text/language as ported in TsSharp.XTextLanguage). Like Go, a malformed or
    /// unknown input yields ok=false together with whatever part of the tag could be parsed (e.g. "en-" → ("en",
    /// false), "xx-CZ" → ("und-CZ", false)); callers frequently ignore ok.
    /// </summary>
    public static (Locale locale, bool ok) Parse(string localeStr)
    {
        // Parse gracefully fails.
        (LanguageTag tag, Exception? err) = LanguagePkg.Parse(localeStr);
        return (new Locale(tag), err is null);
    }
}
