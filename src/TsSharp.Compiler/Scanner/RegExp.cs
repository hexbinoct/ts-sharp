// Ported from TypeScript v7.1.2: tsc/internal/scanner/regexp.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
// PLACEHOLDER: only the declarations scanner.go needs; the regular expression checker itself is being ported.
#nullable disable
using System;
using TsSharp.Core;
using TsSharp.DiagnosticMessages;

namespace TsSharp.Scanning;

[Flags]
internal enum RegularExpressionFlags
{
    None = 0,
    HasIndices = 1 << 0, // d
    Global = 1 << 1, // g
    IgnoreCase = 1 << 2, // i
    Multiline = 1 << 3, // m
    DotAll = 1 << 4, // s
    Unicode = 1 << 5, // u
    UnicodeSets = 1 << 6, // v
    Sticky = 1 << 7, // y
    AnyUnicodeMode = Unicode | UnicodeSets,
    Modifiers = IgnoreCase | Multiline | DotAll,
}

public sealed partial class Scanner
{
    /// <summary>Go: <c>charCodeToRegExpFlag[ch]</c>; returns None when the map has no entry.</summary>
    internal static RegularExpressionFlags charCodeToRegExpFlag(int ch) => ch switch
    {
        'd' => RegularExpressionFlags.HasIndices,
        'g' => RegularExpressionFlags.Global,
        'i' => RegularExpressionFlags.IgnoreCase,
        'm' => RegularExpressionFlags.Multiline,
        's' => RegularExpressionFlags.DotAll,
        'u' => RegularExpressionFlags.Unicode,
        'v' => RegularExpressionFlags.UnicodeSets,
        'y' => RegularExpressionFlags.Sticky,
        _ => RegularExpressionFlags.None,
    };

    internal static ScriptTarget regExpFlagToFirstAvailableLanguageVersion(RegularExpressionFlags flag) => flag switch
    {
        RegularExpressionFlags.HasIndices => ScriptTarget.ES2022,
        RegularExpressionFlags.DotAll => ScriptTarget.ES2018,
        RegularExpressionFlags.UnicodeSets => ScriptTarget.ES2024,
        _ => ScriptTarget.None,
    };

    internal void checkRegularExpressionFlagAvailability(RegularExpressionFlags flag, int pos, int size)
    {
        var availableFrom = regExpFlagToFirstAvailableLanguageVersion(flag);
        if (availableFrom != ScriptTarget.None && languageVersion() < availableFrom)
        {
            errorAt(Diagnostics.This_regular_expression_flag_is_only_available_when_targeting_0_or_later, pos, size, availableFrom.String().ToLowerInvariant());
        }
    }
}

internal sealed class RegExpParser
{
    internal readonly Scanner scanner;
    internal readonly int end;
    internal readonly RegularExpressionFlags regExpFlags;
    internal readonly bool anyUnicodeMode;
    internal readonly bool unicodeSetsMode;
    internal readonly bool annexB;
    internal readonly bool namedCaptureGroups;

    internal RegExpParser(Scanner scanner, int end, RegularExpressionFlags regExpFlags, bool anyUnicodeMode, bool unicodeSetsMode, bool annexB, bool namedCaptureGroups)
    {
        this.scanner = scanner;
        this.end = end;
        this.regExpFlags = regExpFlags;
        this.anyUnicodeMode = anyUnicodeMode;
        this.unicodeSetsMode = unicodeSetsMode;
        this.annexB = annexB;
        this.namedCaptureGroups = namedCaptureGroups;
    }

    internal void run() => throw new NotImplementedException("port: scanner/regexp.go:run");
}
