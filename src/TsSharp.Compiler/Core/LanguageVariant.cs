// Ported from TypeScript v7.1.2: tsc/internal/core/languagevariant.go, scriptkind.go,
//   languagevariant_stringer_generated.go, scriptkind_stringer_generated.go, modulekind_stringer_generated.go,
//   scripttarget_stringer_generated.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System.Globalization;

namespace TsSharp.Core;

/// <summary>Go: <c>core.LanguageVariant</c> (int32).</summary>
public enum LanguageVariant
{
    Standard = 0,
    JSX = 1,
}

/// <summary>Go: <c>core.ScriptKind</c> (int32).</summary>
public enum ScriptKind
{
    Unknown = 0,
    JS = 1,
    JSX = 2,
    TS = 3,
    TSX = 4,

    // Value 5 is reserved (formerly ScriptKindExternal).

    JSON = 6,

    // Value 7 is reserved (formerly ScriptKindDeferred).
}

/// <summary>Go stringer outputs for core enums (exact Go text, used in baselines/debug output).</summary>
public static partial class OptionEnumExtensions
{
    /// <summary>Go: <c>LanguageVariant.String()</c> (stringer, untrimmed: <c>"LanguageVariantJSX"</c>).</summary>
    public static string String(this LanguageVariant i) => i switch
    {
        LanguageVariant.Standard => "LanguageVariantStandard",
        LanguageVariant.JSX => "LanguageVariantJSX",
        _ => "LanguageVariant(" + ((long)i).ToString(CultureInfo.InvariantCulture) + ")",
    };

    /// <summary>Go: <c>ScriptKind.String()</c> (stringer, untrimmed: <c>"ScriptKindTS"</c>).</summary>
    public static string String(this ScriptKind i) => i switch
    {
        ScriptKind.Unknown => "ScriptKindUnknown",
        ScriptKind.JS => "ScriptKindJS",
        ScriptKind.JSX => "ScriptKindJSX",
        ScriptKind.TS => "ScriptKindTS",
        ScriptKind.TSX => "ScriptKindTSX",
        ScriptKind.JSON => "ScriptKindJSON",
        _ => "ScriptKind(" + ((long)i).ToString(CultureInfo.InvariantCulture) + ")",
    };

    /// <summary>Go: <c>ModuleKind.String()</c> (stringer with trimmed prefix: <c>"CommonJS"</c>).</summary>
    public static string String(this ModuleKind i) => i switch
    {
        ModuleKind.None => "None",
        ModuleKind.CommonJS => "CommonJS",
        ModuleKind.AMD => "AMD",
        ModuleKind.UMD => "UMD",
        ModuleKind.System => "System",
        ModuleKind.ES2015 => "ES2015",
        ModuleKind.ES2020 => "ES2020",
        ModuleKind.ES2022 => "ES2022",
        ModuleKind.ESNext => "ESNext",
        ModuleKind.Node16 => "Node16",
        ModuleKind.Node18 => "Node18",
        ModuleKind.Node20 => "Node20",
        ModuleKind.NodeNext => "NodeNext",
        ModuleKind.Preserve => "Preserve",
        _ => "ModuleKind(" + ((long)i).ToString(CultureInfo.InvariantCulture) + ")",
    };

    /// <summary>Go: <c>ScriptTarget.String()</c> (stringer with trimmed prefix: <c>"ES2015"</c>).</summary>
    public static string String(this ScriptTarget i) => i switch
    {
        ScriptTarget.None => "None",
        ScriptTarget.ES5 => "ES5",
        ScriptTarget.ES2015 => "ES2015",
        ScriptTarget.ES2016 => "ES2016",
        ScriptTarget.ES2017 => "ES2017",
        ScriptTarget.ES2018 => "ES2018",
        ScriptTarget.ES2019 => "ES2019",
        ScriptTarget.ES2020 => "ES2020",
        ScriptTarget.ES2021 => "ES2021",
        ScriptTarget.ES2022 => "ES2022",
        ScriptTarget.ES2023 => "ES2023",
        ScriptTarget.ES2024 => "ES2024",
        ScriptTarget.ES2025 => "ES2025",
        ScriptTarget.ES2026 => "ES2026",
        ScriptTarget.ESNext => "ESNext",
        ScriptTarget.JSON => "JSON",
        _ => "ScriptTarget(" + ((long)i).ToString(CultureInfo.InvariantCulture) + ")",
    };
}
