// Ported from TypeScript v7.1.2: tsc/internal/stringutil/identifier.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.

namespace TsSharp.Core;

public static partial class StringUtil
{
    /// <summary>
    /// Reports whether <paramref name="ch"/> may begin an ECMAScript identifier (ID_Start or Other_ID_Start,
    /// Unicode 15.1 as pinned by tsgo's generated table).
    /// </summary>
    public static bool IsUnicodeIdentifierStart(int ch) =>
        CharUtil.IsInRangeTable(UnicodeESNextIdentifierStartR16, UnicodeESNextIdentifierStartR32, ch);

    /// <summary>
    /// Reports whether <paramref name="ch"/> may appear after the first character of an ECMAScript identifier
    /// (ID_Continue or Other_ID_Continue, which also includes ID_Start).
    /// </summary>
    public static bool IsUnicodeIdentifierPart(int ch) =>
        CharUtil.IsInRangeTable(UnicodeESNextIdentifierPartR16, UnicodeESNextIdentifierPartR32, ch);
}
